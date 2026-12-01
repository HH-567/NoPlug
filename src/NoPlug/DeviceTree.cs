using System.IO;
using System.Runtime.InteropServices;

namespace NoPlug;

/// <summary>
/// 判断一个卷是“可移动磁盘”还是“USB 总线上的磁盘”。
/// 关键点：USB 固态硬盘 / 移动硬盘盒在 Windows 里多数被报告为 Fixed（DriveType.Fixed），
/// 只看 DriveType 会漏掉；这里用 IOCTL_STORAGE_QUERY_PROPERTY 读总线类型（BusType=USB）。
/// 全部走 P/Invoke，不依赖 WMI，也不需要管理员权限。
/// </summary>
internal static class DeviceTree
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 0x01;
    private const uint FILE_SHARE_WRITE = 0x02;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;

    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
    private const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;

    private const uint StorageDeviceProperty = 0;

    private static readonly IntPtr InvalidHandle = new(-1);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr handle, uint ioControlCode,
        IntPtr inBuffer, uint inBufferSize, IntPtr outBuffer, uint outBufferSize,
        out uint bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(string rootPathName,
        [Out] char[]? volumeNameBuffer, int volumeNameSize,
        out uint volumeSerialNumber, out uint maximumComponentLength,
        out uint fileSystemFlags, [Out] char[]? fileSystemNameBuffer, int fileSystemNameSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY
    {
        public uint PropertyId;
        public uint QueryType;
        public byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_DEVICE_DESCRIPTOR
    {
        public uint Version;
        public uint Size;
        public byte DeviceType;
        public byte DeviceTypeModifier;
        public byte RemovableMedia;
        public byte CommandQueueing;
        public uint VendorIdOffset;
        public uint ProductIdOffset;
        public uint ProductRevisionOffset;
        public uint SerialNumberOffset;
        public uint BusType;
        public uint RawPropertiesLength;
        // 后面紧跟一块变长字节数据（各项 ID 字符串都在里面）
    }

    /// <summary>磁盘总线类型（见 STORAGE_BUS_TYPE 枚举）。</summary>
    public const uint BusTypeUsb = 0x07;

    /// <summary>卷信息快照。</summary>
    public sealed class VolumeInfo
    {
        public string Root { get; init; } = "";
        public uint Serial { get; init; }
        public string VolumeLabel { get; init; } = "";
        public bool RemovableDriveType { get; init; }
        public uint DiskNumber { get; init; }
        public uint BusType { get; init; }
        public string Vendor { get; init; } = "";
        public string Product { get; init; } = "";

        public bool IsUsb => BusType == BusTypeUsb;

        public string Key => $"SN{Serial:X8}";

        public string Describe()
        {
            var bus = BusType switch
            {
                0x00 => "SCSI",
                0x01 => "ATAPI",
                0x02 => "ATA",
                0x03 => "1394",
                0x04 => "SSA",
                0x05 => "光纤",
                0x06 => "RAID",
                0x07 => "USB",
                0x08 => "iSCSI",
                0x09 => "SAS",
                0x0A => "SATA",
                0x0B => "SD",
                0x0C => "MMC",
                0x0D => "虚拟",
                0x0E => "存储空间",
                0x0F => "NVMe",
                0x10 => "SCM",
                0x11 => "UFS",
                _ => $"0x{BusType:X}",
            };
            var label = string.IsNullOrWhiteSpace(VolumeLabel) ? "（无卷标）" : VolumeLabel;
            var model = string.Join(' ', new[] { Vendor, Product }.Where(s => !string.IsNullOrWhiteSpace(s)));
            return $"{Root} 卷标={label} 总线={bus}{(model.Length > 0 ? " 型号=" + model : "")}";
        }
    }

    /// <summary>读取某个卷（例如 "E:\"）的信息；读不到返回 null（未格式化 / 无介质 / 无权限）。</summary>
    public static VolumeInfo? InspectVolume(string root, bool removableDriveType)
    {
        try
        {
            var nameBuf = new char[261];
            if (!GetVolumeInformationW(root, nameBuf, nameBuf.Length, out var serial, out _, out _, null, 0))
                return null;

            var len = Array.IndexOf(nameBuf, '\0');
            var label = new string(nameBuf, 0, len < 0 ? nameBuf.Length : len);

            uint diskNumber = 0, busType = 0;
            string vendor = "", product = "";
            TryQueryDiskInfo(root, out diskNumber, out busType, out vendor, out product);

            return new VolumeInfo
            {
                Root = root,
                Serial = serial,
                VolumeLabel = label,
                RemovableDriveType = removableDriveType,
                DiskNumber = diskNumber,
                BusType = busType,
                Vendor = vendor,
                Product = product,
            };
        }
        catch
        {
            return null;
        }
    }

    private static void TryQueryDiskInfo(string root, out uint diskNumber, out uint busType, out string vendor, out string product)
    {
        diskNumber = 0;
        busType = 0;
        vendor = "";
        product = "";

        // 卷根路径要带反斜杠，例如 "E:\"
        var volumePath = root.EndsWith('\\') ? root : root + "\\";
        var handle = CreateFileW(volumePath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle == IntPtr.Zero || handle == InvalidHandle) return;

        try
        {
            diskNumber = TryGetDiskNumber(handle);
            if (!TryQueryDescriptor(handle, out busType, out vendor, out product) && diskNumber > 0)
            {
                // 卷上查不到时，改从 \\.\PhysicalDriveN 查
                var diskHandle = CreateFileW($@"\\.\PhysicalDrive{diskNumber}", GENERIC_READ,
                    FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (diskHandle != IntPtr.Zero && diskHandle != InvalidHandle)
                {
                    try { TryQueryDescriptor(diskHandle, out busType, out vendor, out product); }
                    finally { CloseHandle(diskHandle); }
                }
            }
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static uint TryGetDiskNumber(IntPtr volumeHandle)
    {
        var size = (uint)Marshal.SizeOf<STORAGE_DEVICE_NUMBER>();
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (DeviceIoControl(volumeHandle, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0,
                    buffer, size, out _, IntPtr.Zero))
            {
                var info = Marshal.PtrToStructure<STORAGE_DEVICE_NUMBER>(buffer);
                return info.DeviceNumber;
            }
            return 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_DEVICE_NUMBER
    {
        public uint DeviceType;
        public uint DeviceNumber;
        public uint PartitionNumber;
    }

    private static bool TryQueryDescriptor(IntPtr handle, out uint busType, out string vendor, out string product)
    {
        busType = 0;
        vendor = "";
        product = "";

        const int bufferSize = 1024;
        var buffer = Marshal.AllocHGlobal(bufferSize);
        var query = Marshal.AllocHGlobal(Marshal.SizeOf<STORAGE_PROPERTY_QUERY>());
        try
        {
            var q = new STORAGE_PROPERTY_QUERY { PropertyId = StorageDeviceProperty, QueryType = 0 };
            Marshal.StructureToPtr(q, query, false);

            if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, query,
                    (uint)Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(), buffer, bufferSize, out _, IntPtr.Zero))
            {
                return false;
            }

            var desc = Marshal.PtrToStructure<STORAGE_DEVICE_DESCRIPTOR>(buffer);
            busType = desc.BusType;
            vendor = ReadAnsi(buffer, (int)desc.VendorIdOffset);
            product = ReadAnsi(buffer, (int)desc.ProductIdOffset);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            Marshal.FreeHGlobal(query);
        }
    }

    private static string ReadAnsi(IntPtr buffer, int offset)
    {
        if (offset <= 0) return "";
        var ptr = IntPtr.Add(buffer, offset);
        var s = Marshal.PtrToStringAnsi(ptr);
        return (s ?? "").Trim();
    }

    /// <summary>枚举当前可用的卷（只含真正挂载的盘符）。</summary>
    public static IReadOnlyList<VolumeInfo> EnumerateVolumes()
    {
        var result = new List<VolumeInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType is not (DriveType.Removable or DriveType.Fixed)) continue;
                if (!d.IsReady) continue;
                var info = InspectVolume(d.RootDirectory.FullName, d.DriveType == DriveType.Removable);
                if (info != null) result.Add(info);
            }
            catch
            {
                // 忽略单个卷的读取错误（常见于刚插入 / 刚拔出的瞬间）
            }
        }
        return result;
    }

    /// <summary>快速判断：这个卷是不是插着 USB 存储（用于启动时的基线判断）。</summary>
    public static bool IsUsbAttached(string root)
    {
        var info = InspectVolume(root, false);
        return info?.IsUsb == true;
    }
}
