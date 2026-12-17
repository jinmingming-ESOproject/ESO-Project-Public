using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Eso.Studio.Xts;

public enum EsoXtsFormat
{
    Eso2,
    Eso3,
}

public sealed class EsoXtsDiskInfo
{
    public required EsoXtsFormat Format { get; init; }
    public required int HeaderSize { get; init; }
    public required uint SectorSize { get; init; }
    public required ulong PlainLength { get; init; }
    public required ulong SectorCount { get; init; }
    public required ulong BlockSize { get; init; }
    public required bool ThinProvisioned { get; init; }
    public required byte[] VolumeId { get; init; }
    public required byte[] KeyCheck { get; init; }

    public string FormatLabel => Format == EsoXtsFormat.Eso2 ? "ESO2" : "ESO3";
    public string Extension => Format == EsoXtsFormat.Eso2 ? ".eso2" : ".eso3";
    public string SizeLabel => FormatBytes(PlainLength);
    public string AddressBitsLabel => Format == EsoXtsFormat.Eso2 ? "32 位 LBA" : "64 位 LBA";

    private static string FormatBytes(ulong value)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double number = value;
        int unit = 0;
        while (number >= 1024 && unit < units.Length - 1)
        {
            number /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{number:0} {units[unit]}"
            : $"{number:0.##} {units[unit]}";
    }
}

public static class EsoXtsFormatDetector
{
    public const string Eso2Magic = "ESO2";
    public const string Eso3Magic = "ESO3";

    public static bool IsEsoXtsExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".eso2", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".eso3", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".esox", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsKnownExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".eso", StringComparison.OrdinalIgnoreCase)
            || IsEsoXtsExtension(path);
    }

    public static EsoXtsFormat? Detect(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 4096,
                FileOptions.RandomAccess);
            if (stream.Length < 4) return null;
            Span<byte> magic = stackalloc byte[4];
            stream.ReadExactly(magic);
            return MatchMagic(magic);
        }
        catch
        {
            return null;
        }
    }

    public static EsoXtsDiskInfo ReadInfo(string path)
    {
        var format = Detect(path)
            ?? throw new InvalidDataException("不是有效的 ESO2 / ESO3 容器。");

        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 4096,
            FileOptions.RandomAccess);

        if (format == EsoXtsFormat.Eso2)
        {
            if (stream.Length < EsoV2Header.Size)
                throw new InvalidDataException($"ESO2 文件小于 {EsoV2Header.Size} 字节头。");
            byte[] bytes = new byte[EsoV2Header.Size];
            stream.ReadExactly(bytes);
            var header = EsoV2Header.Parse(bytes);
            return new EsoXtsDiskInfo
            {
                Format = EsoXtsFormat.Eso2,
                HeaderSize = EsoV2Header.Size,
                SectorSize = header.SectorSize,
                PlainLength = checked((ulong)header.PlainLength),
                SectorCount = header.SectorCount,
                BlockSize = header.BlockSize,
                ThinProvisioned = header.IsThinProvisioned,
                VolumeId = header.VolumeId.ToArray(),
                KeyCheck = header.KeyCheck.ToArray(),
            };
        }
        else
        {
            if (stream.Length < Eso3Header.Size)
                throw new InvalidDataException($"ESO3 文件小于 {Eso3Header.Size} 字节头。");
            byte[] bytes = new byte[Eso3Header.Size];
            stream.ReadExactly(bytes);
            var header = Eso3Header.Parse(bytes);
            return new EsoXtsDiskInfo
            {
                Format = EsoXtsFormat.Eso3,
                HeaderSize = Eso3Header.Size,
                SectorSize = header.SectorSize,
                PlainLength = header.PlainLength,
                SectorCount = header.SectorCount,
                BlockSize = header.BlockSize,
                ThinProvisioned = (header.Flags & Eso3Header.FlagThinProvisioned) != 0,
                VolumeId = header.VolumeId.ToArray(),
                KeyCheck = header.KeyCheck.ToArray(),
            };
        }
    }

    public static byte[] ParseDek(string text)
    {
        string normalized = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        if (normalized.Length != XtsKey.DekSize * 2)
            throw new ArgumentException("DEK 必须是 32 字节（64 个十六进制字符）。");
        try
        {
            return Convert.FromHexString(normalized);
        }
        catch (FormatException)
        {
            throw new ArgumentException("DEK 只能包含 0-9、A-F 十六进制字符。");
        }
    }

    public static byte[] DeriveXtsKey(EsoXtsDiskInfo info, byte[] dek)
        => info.Format == EsoXtsFormat.Eso2
            ? XtsKey.DeriveXtsKey(dek, info.VolumeId)
            : XtsKey.DeriveXtsKeyV3(dek, info.VolumeId);

    public static void ValidateKey(EsoXtsDiskInfo info, byte[] dek)
    {
        byte[] expected = info.Format == EsoXtsFormat.Eso2
            ? XtsKey.ComputeKeyCheck(dek, info.VolumeId)
            : XtsKey.ComputeKeyCheckV3(dek, info.VolumeId);
        if (!CryptographicOperations.FixedTimeEquals(expected, info.KeyCheck))
            throw new InvalidDataException("DEK 与该 ESO2/ESO3 容器的 key check 不匹配。");
    }

    public static void CreateEmpty(
        string path,
        EsoXtsFormat format,
        long sizeGb,
        byte[] dek,
        uint sectorSize)
    {
        if (File.Exists(path))
            throw new IOException("目标文件已存在，未覆盖：" + path);
        if (sizeGb <= 0)
            throw new ArgumentException("容量必须大于 0 GB。");
        if (!EsoV2Header.IsValidSectorSize(sectorSize))
            throw new ArgumentException("扇区大小必须是 512–65536 之间的 2 的幂。");

        long plainLength = checked(sizeGb * 1024L * 1024L * 1024L);
        if (format == EsoXtsFormat.Eso2)
        {
            using XtsBlockDevice device = XtsBlockDevice.Create(
                path,
                plainLength,
                dek,
                sectorSize,
                blockSize: 1024 * 1024);
            return;
        }

        using Eso3BlockDevice device3 = Eso3BlockDevice.Create(
            path,
            checked((ulong)plainLength),
            dek,
            sectorSize,
            blockSize: Eso3Header.DefaultBlockSize);
    }

    public static string DefaultExtension(EsoXtsFormat format)
        => format == EsoXtsFormat.Eso2 ? ".eso2" : ".eso3";

    public static string Label(EsoXtsFormat format)
        => format == EsoXtsFormat.Eso2
            ? "ESO2 · 32 位 LBA · .eso2"
            : "ESO3 · 64 位 LBA · .eso3";

    private static EsoXtsFormat? MatchMagic(ReadOnlySpan<byte> magic)
    {
        if (magic.SequenceEqual(Encoding.ASCII.GetBytes(Eso2Magic)))
            return EsoXtsFormat.Eso2;
        if (magic.SequenceEqual(Encoding.ASCII.GetBytes(Eso3Magic)))
            return EsoXtsFormat.Eso3;
        return null;
    }
}
