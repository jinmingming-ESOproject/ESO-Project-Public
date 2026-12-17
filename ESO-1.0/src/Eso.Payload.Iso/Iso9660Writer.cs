using System.Buffers.Binary;
using System.Text;
using Eso.Core.Format;
using Eso.Core.Vfs;

namespace Eso.Core.Iso;

/// <summary>
/// 纯托管 ISO9660 + Joliet 写入器（双目录树：主卷 8.3 名 + Joliet 长名）。
/// 生成标准光盘镜像，Windows 可直接挂载；文件内容按 2048 字节扇区对齐。
/// </summary>
public static class Iso9660Writer
{
    private const int SectorSize = 2048;
    private const int MaxNameChars = 100;
    private const long MaxVolumeBytes = 1_500_000_000;

    public static byte[] Build(VfsNode root, string volumeLabel = "ESO VOLUME")
    {
        if (root.TotalBytes() > MaxVolumeBytes)
            throw new EsoFormatException("卷内容超过 1.5GB，当前写入器不支持。");

        var treeA = BuildPlan(root, primary: true);
        var treeB = BuildPlan(root, primary: false);
        var planA = PlanTree(treeA);
        var planB = PlanTree(treeB);
        var files = CollectFiles(treeA);

        int ptSizeA = PathTableSize(treeA, primary: true);
        int ptSizeB = PathTableSize(treeB, primary: false);
        int ptSectorsA = Sectors(ptSizeA);
        int ptSectorsB = Sectors(ptSizeB);

        int dirSectorsA = planA.Sum(d => Sectors(d.Size));
        int dirSectorsB = planB.Sum(d => Sectors(d.Size));

        long next = 19;
        long pvdPathL = next; next += ptSectorsA;
        long pvdPathM = next; next += ptSectorsA;
        long svdPathL = next; next += ptSectorsB;
        long svdPathM = next; next += ptSectorsB;

        long dirAStart = next; next += dirSectorsA;
        long dirBStart = next; next += dirSectorsB;
        long filesStart = next;

        AssignDirectoryLbas(planA, dirAStart);
        AssignDirectoryLbas(planB, dirBStart);

        long cursor = filesStart;
        var fileLbas = new Dictionary<VfsNode, long>();
        foreach (var (node, _) in files)
        {
            fileLbas[node] = cursor;
            cursor += Sectors(node.Content?.Length ?? 0);
        }

        long totalSectors = cursor;
        if (totalSectors > uint.MaxValue) throw new EsoFormatException("卷扇区数量超出 ISO9660 32 位限制。");
        if (totalSectors * SectorSize > int.MaxValue)
            throw new EsoFormatException("卷镜像超过单数组上限（约 2GB）。");

        var image = new byte[totalSectors * SectorSize];
        WriteVolumeDescriptor(image, 16, isSvd: false, totalSectors, ptSizeA, pvdPathL, pvdPathM, treeA);
        WriteVolumeDescriptor(image, 17, isSvd: true, totalSectors, ptSizeB, svdPathL, svdPathM, treeB);
        WriteTerminator(image, 18);
        WritePathTable(image, pvdPathL, planA, primary: true, littleEndian: true);
        WritePathTable(image, pvdPathM, planA, primary: true, littleEndian: false);
        WritePathTable(image, svdPathL, planB, primary: false, littleEndian: true);
        WritePathTable(image, svdPathM, planB, primary: false, littleEndian: false);
        WriteDirectories(image, planA, primary: true, fileLbas);
        WriteDirectories(image, planB, primary: false, fileLbas);
        WriteFiles(image, files, fileLbas);
        return image;
    }

    /// <summary>
    /// 与 <see cref="Build"/> 生成同样的 ISO9660/Joliet 镜像，但直接按扇区写入文件：
    /// 元数据按计划落盘，文件内容逐文件顺序写入，不再分配整卷 byte[]。
    /// </summary>
    public static void BuildToFile(VfsNode root, string path, string volumeLabel = "ESO VOLUME",
        IProgress<double>? progress = null)
    {
        if (root.TotalBytes() > MaxVolumeBytes)
            throw new EsoFormatException("卷内容超过 1.5GB，当前写入器不支持。");

        var treeA = BuildPlan(root, primary: true);
        var treeB = BuildPlan(root, primary: false);
        var planA = PlanTree(treeA);
        var planB = PlanTree(treeB);
        var files = CollectFiles(treeA);

        int ptSizeA = PathTableSize(treeA, primary: true);
        int ptSizeB = PathTableSize(treeB, primary: false);
        int ptSectorsA = Sectors(ptSizeA);
        int ptSectorsB = Sectors(ptSizeB);

        int dirSectorsA = planA.Sum(d => Sectors(d.Size));
        int dirSectorsB = planB.Sum(d => Sectors(d.Size));

        long next = 19;
        long pvdPathL = next; next += ptSectorsA;
        long pvdPathM = next; next += ptSectorsA;
        long svdPathL = next; next += ptSectorsB;
        long svdPathM = next; next += ptSectorsB;

        long dirAStart = next; next += dirSectorsA;
        long dirBStart = next; next += dirSectorsB;
        long filesStart = next;

        AssignDirectoryLbas(planA, dirAStart);
        AssignDirectoryLbas(planB, dirBStart);

        long cursor = filesStart;
        var fileLbas = new Dictionary<VfsNode, long>();
        foreach (var (node, _) in files)
        {
            fileLbas[node] = cursor;
            cursor += Sectors(node.Content?.Length ?? 0);
        }

        long totalSectors = cursor;
        if (totalSectors > uint.MaxValue) throw new EsoFormatException("卷扇区数量超出 ISO9660 32 位限制。");

        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.SetLength(totalSectors * SectorSize);

        var sector = new byte[SectorSize];
        WriteVolumeDescriptor(sector, 0, isSvd: false, totalSectors, ptSizeA, pvdPathL, pvdPathM, treeA);
        WriteSector(output, sector, 16);
        WriteVolumeDescriptor(sector, 0, isSvd: true, totalSectors, ptSizeB, svdPathL, svdPathM, treeB);
        WriteSector(output, sector, 17);
        Array.Clear(sector);
        WriteTerminator(sector, 0);
        WriteSector(output, sector, 18);

        var table = new byte[ptSectorsA * SectorSize];
        WritePathTable(table, 0, planA, primary: true, littleEndian: true);
        WriteSector(output, table, pvdPathL);
        table = new byte[ptSectorsA * SectorSize];
        WritePathTable(table, 0, planA, primary: true, littleEndian: false);
        WriteSector(output, table, pvdPathM);
        table = new byte[ptSectorsB * SectorSize];
        WritePathTable(table, 0, planB, primary: false, littleEndian: true);
        WriteSector(output, table, svdPathL);
        table = new byte[ptSectorsB * SectorSize];
        WritePathTable(table, 0, planB, primary: false, littleEndian: false);
        WriteSector(output, table, svdPathM);

        foreach (var dir in planA)
        {
            var buffer = new byte[dir.Size];
            FillDirectory(buffer.AsSpan(), dir, planA, primary: true, fileLbas);
            WriteSector(output, buffer, dir.Lba);
        }
        foreach (var dir in planB)
        {
            var buffer = new byte[dir.Size];
            FillDirectory(buffer.AsSpan(), dir, planB, primary: false, fileLbas);
            WriteSector(output, buffer, dir.Lba);
        }

        for (int i = 0; i < files.Count; i++)
        {
            var (node, _) = files[i];
            var content = node.Content ?? Array.Empty<byte>();
            if (content.Length == 0) continue;
            output.Seek(fileLbas[node] * SectorSize, SeekOrigin.Begin);
            output.Write(content, 0, content.Length);
            if (i % 64 == 0 || i == files.Count - 1)
                progress?.Report(files.Count == 0 ? 1 : (i + 1) / (double)files.Count);
        }
        output.Flush();
    }

    private static void WriteSector(FileStream output, byte[] data, long sector)
    {
        output.Seek(sector * SectorSize, SeekOrigin.Begin);
        output.Write(data, 0, data.Length);
    }

    private sealed class DirPlan
    {
        public required VfsNode Node { get; init; }
        public required string Name { get; init; }
        public int Index { get; set; }
        public int ParentIndex { get; set; } = -1;
        public long Lba { get; set; }
        public int Size { get; set; }
        public List<DirPlan> Dirs { get; } = new();
        public List<VfsNode> FileNodes { get; } = new();
        public List<Record> Records { get; } = new();
    }

    private readonly record struct Record(string Name, bool IsDirectory, VfsNode? File, DirPlan? Dir);

    private static DirPlan BuildPlan(VfsNode root, bool primary)
    {
        var planRoot = new DirPlan { Node = root, Name = "" };
        BuildChildren(planRoot, primary, 0);
        return planRoot;
    }

    private static void BuildChildren(DirPlan plan, bool primary, int depth)
    {
        if (depth > 32) throw new EsoFormatException("目录层级过深（超过 32 层）。");
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dirs = new List<DirPlan>();
        var files = new List<VfsNode>();

        foreach (var child in plan.Node.Children
                     .OrderBy(c => c.IsDirectory ? 0 : 1)
                     .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
        {
            var name = primary ? MakePrimaryName(child.Name, child.IsDirectory, usedNames)
                               : MakeJolietName(child.Name, usedNames);
            if (child.IsDirectory)
            {
                var dirPlan = new DirPlan { Node = child, Name = name };
                dirs.Add(dirPlan);
                plan.Dirs.Add(dirPlan);
                BuildChildren(dirPlan, primary, depth + 1);
            }
            else
            {
                if ((child.Content?.Length ?? 0) > int.MaxValue)
                    throw new EsoFormatException($"单个文件超过 2GB：{child.Name}");
                files.Add(child);
                plan.FileNodes.Add(child);
            }
            plan.Records.Add(child.IsDirectory
                ? new Record(name, true, null, dirs[^1])
                : new Record(name, false, child, null));
        }

        // 路径表要求父目录先于子目录，编号在 Flatten 中按 BFS 完成。
        plan.Size = MeasureDirectory(plan.Records, primary);
    }

    private static List<DirPlan> Flatten(DirPlan root)
    {
        var result = new List<DirPlan>();
        var queue = new Queue<DirPlan>();
        queue.Enqueue(root);
        root.Index = 0;
        root.ParentIndex = 0;
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            result.Add(current);
            foreach (var child in current.Dirs)
            {
                child.Index = result.Count;
                child.ParentIndex = current.Index;
                queue.Enqueue(child);
            }
        }
        return result;
    }

    private static List<DirPlan> PlanTree(DirPlan root) => Flatten(root);

    private static List<(VfsNode Node, DirPlan Dir)> CollectFiles(DirPlan root)
    {
        var list = new List<(VfsNode, DirPlan)>();
        foreach (var dir in PlanTree(root))
            foreach (var file in dir.FileNodes)
                list.Add((file, dir));
        return list;
    }

    private static int MeasureDirectory(List<Record> records, bool primary)
    {
        int position = 0;
        position = AppendLength(position, 34); // "."
        position = AppendLength(position, 34); // ".."
        foreach (var record in records)
        {
            int nameBytes = primary
                ? Encoding.ASCII.GetByteCount(record.Name)
                : Encoding.BigEndianUnicode.GetByteCount(record.Name);
            position = AppendLength(position, RecordLength(nameBytes));
        }
        return Align(position, SectorSize);
    }

    private static int AppendLength(int position, int length)
    {
        if (position % SectorSize + length > SectorSize)
            position = Align(position, SectorSize);
        return position + length;
    }

    private static int RecordLength(int nameBytes) => 33 + nameBytes + ((33 + nameBytes) % 2 == 1 ? 1 : 0);

    private static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
    private static int Sectors(long bytes) => (int)((bytes + SectorSize - 1) / SectorSize);

    private static void AssignDirectoryLbas(List<DirPlan> tree, long start)
    {
        long cursor = start;
        foreach (var dir in tree)
        {
            dir.Lba = cursor;
            cursor += Sectors(dir.Size);
        }
    }

    private static void WriteVolumeDescriptor(byte[] image, int sector, bool isSvd, long totalSectors,
        int pathTableSize, long pathTableL, long pathTableM, DirPlan root)
    {
        int at = sector * SectorSize;
        var span = image.AsSpan(at, SectorSize);
        span.Clear();
        span[0] = isSvd ? (byte)2 : (byte)1;
        Encoding.ASCII.GetBytes("CD001", 0, 5, image, at + 1);
        span[6] = 1;
        if (isSvd)
        {
            Encoding.ASCII.GetBytes("%/E", 0, 3, image, at + 88);
        }

        WritePaddedAscii(span.Slice(8, 32), "ESO");
        WritePaddedAscii(span.Slice(40, 32), "ESO VOLUME");
        WriteBothEndian32(span.Slice(80, 8), totalSectors);
        WriteBothEndian16(span.Slice(120, 4), 1);
        WriteBothEndian16(span.Slice(124, 4), 1);
        WriteBothEndian16(span.Slice(128, 4), SectorSize);
        WriteBothEndian32(span.Slice(132, 8), (uint)pathTableSize);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(140, 4), (uint)pathTableL);
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(148, 4), (uint)pathTableM);
        WriteAsciiDate(span.Slice(813, 17), DateTime.Now);
        WriteAsciiDate(span.Slice(830, 17), DateTime.Now);
        WriteAsciiDate(span.Slice(847, 17), DateTime.Now);
        WriteAsciiDate(span.Slice(864, 17), DateTime.Now);
        span[881] = 1;
        WriteRootRecord(span.Slice(156, 34), root.Lba, root.Size, DateTime.Now);
    }

    private static void WriteRootRecord(Span<byte> span, long extent, int size, DateTime time)
    {
        span.Clear();
        span[0] = 34;
        WriteBothEndian32(span.Slice(2, 8), (uint)extent);
        WriteBothEndian32(span.Slice(10, 8), (uint)size);
        WriteRecordDate(span.Slice(18, 7), time);
        span[25] = 0x02;
        WriteBothEndian16(span.Slice(28, 4), 1);
        span[32] = 1;
        span[33] = 0;
    }

    private static void WriteTerminator(byte[] image, int sector)
    {
        int at = sector * SectorSize;
        image[at] = 255;
        Encoding.ASCII.GetBytes("CD001", 0, 5, image, at + 1);
        image[at + 6] = 1;
    }

    private static void WritePathTable(byte[] image, long lba, List<DirPlan> tree, bool primary, bool littleEndian)
    {
        int at = (int)(lba * SectorSize);
        int position = 0;
        foreach (var dir in tree)
        {
            byte[] name = dir.Index == 0
                ? new byte[] { 0x00 }
                : primary ? Encoding.ASCII.GetBytes(dir.Name) : Encoding.BigEndianUnicode.GetBytes(dir.Name);
            int entryLength = 8 + name.Length;
            if (entryLength % 2 == 1) entryLength++;
            image[at + position] = (byte)name.Length;
            image[at + position + 1] = 0;
            WriteUInt32(image.AsSpan(at + position + 2, 4), (uint)dir.Lba, littleEndian);
            WriteUInt16(image.AsSpan(at + position + 6, 2), (ushort)((dir.ParentIndex < 0 ? 1 : dir.ParentIndex) + 1), littleEndian);
            name.CopyTo(image, at + position + 8);
            position += entryLength;
        }
    }

    private static void WriteDirectories(byte[] image, List<DirPlan> tree, bool primary, Dictionary<VfsNode, long> fileLbas)
    {
        foreach (var dir in tree)
        {
            int at = (int)(dir.Lba * SectorSize);
            FillDirectory(image.AsSpan(at, dir.Size), dir, tree, primary, fileLbas);
        }
    }

    private static void FillDirectory(Span<byte> buffer, DirPlan dir, List<DirPlan> tree, bool primary,
        Dictionary<VfsNode, long> fileLbas)
    {
        int position = 0;
        position = WriteRecord(buffer, position, new byte[] { 0x00 }, dir.Lba, dir.Size, true, DateTime.Now);
        var parent = dir.ParentIndex <= 0 ? dir : tree[dir.ParentIndex];
        position = WriteRecord(buffer, position, new byte[] { 0x01 }, parent.Lba, parent.Size, true, DateTime.Now);

        foreach (var record in dir.Records)
        {
            byte[] name = primary
                ? Encoding.ASCII.GetBytes(record.Name)
                : Encoding.BigEndianUnicode.GetBytes(record.Name);
            if (record.IsDirectory)
            {
                var child = record.Dir!;
                position = WriteRecord(buffer, position, name, child.Lba, child.Size, true, child.Node.Modified);
            }
            else
            {
                var file = record.File!;
                int size = file.Content?.Length ?? 0;
                bool hidden = (file.Attributes & FileAttributes.Hidden) != 0;
                position = WriteRecord(buffer, position, name, fileLbas[file], size, false, file.Modified, hidden);
            }
        }
    }

    private static int WriteRecord(Span<byte> buffer, int position, byte[] name,
        long extent, int size, bool isDirectory, DateTime time, bool hidden = false)
    {
        int length = RecordLength(name.Length);
        if (position % SectorSize + length > SectorSize)
            position = Align(position, SectorSize);
        var span = buffer.Slice(position, length);
        span.Clear();
        span[0] = (byte)length;
        WriteBothEndian32(span.Slice(2, 8), (uint)extent);
        WriteBothEndian32(span.Slice(10, 8), (uint)size);
        WriteRecordDate(span.Slice(18, 7), time);
        byte flags = 0;
        if (isDirectory) flags |= 0x02;
        if (hidden) flags |= 0x01;
        span[25] = flags;
        WriteBothEndian16(span.Slice(28, 4), 1);
        span[32] = (byte)name.Length;
        name.CopyTo(span[33..]);
        return position + length;
    }

    private static void WriteFiles(byte[] image, List<(VfsNode Node, DirPlan Dir)> files, Dictionary<VfsNode, long> fileLbas)
    {
        foreach (var (node, _) in files)
        {
            var content = node.Content ?? Array.Empty<byte>();
            if (content.Length == 0) continue;
            int at = (int)(fileLbas[node] * SectorSize);
            content.CopyTo(image, at);
        }
    }

    private static void WriteRecordDate(Span<byte> span, DateTime time)
    {
        var local = time.Kind == DateTimeKind.Utc ? time.ToLocalTime() : time;
        span[0] = (byte)Math.Clamp(local.Year - 1900, 0, 255);
        span[1] = (byte)Math.Clamp(local.Month, 1, 12);
        span[2] = (byte)Math.Clamp(local.Day, 1, 31);
        span[3] = (byte)Math.Clamp(local.Hour, 0, 23);
        span[4] = (byte)Math.Clamp(local.Minute, 0, 59);
        span[5] = (byte)Math.Clamp(local.Second, 0, 59);
        span[6] = 0;
    }

    private static void WriteAsciiDate(Span<byte> span, DateTime time)
    {
        var text = time.ToString("yyyyMMddHHmmss") + "00";
        Encoding.ASCII.GetBytes(text).CopyTo(span);
        span[16] = 0;
    }

    private static void WriteBothEndian16(Span<byte> span, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)value);
        BinaryPrimitives.WriteUInt16BigEndian(span[2..], (ushort)value);
    }

    private static void WriteBothEndian32(Span<byte> span, long value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)value);
        BinaryPrimitives.WriteUInt32BigEndian(span[4..], (uint)value);
    }

    private static void WriteUInt16(Span<byte> span, ushort value, bool littleEndian)
    {
        if (littleEndian) BinaryPrimitives.WriteUInt16LittleEndian(span, value);
        else BinaryPrimitives.WriteUInt16BigEndian(span, value);
    }

    private static void WriteUInt32(Span<byte> span, uint value, bool littleEndian)
    {
        if (littleEndian) BinaryPrimitives.WriteUInt32LittleEndian(span, value);
        else BinaryPrimitives.WriteUInt32BigEndian(span, value);
    }

    private static void WritePaddedAscii(Span<byte> span, string text)
    {
        span.Fill((byte)' ');
        var count = Math.Min(text.Length, span.Length);
        Encoding.ASCII.GetBytes(text[..count]).CopyTo(span);
    }

    private static int PathTableSize(DirPlan root, bool primary)
    {
        int size = 0;
        foreach (var dir in PlanTree(root))
        {
            int nameBytes = dir.Index == 0 ? 1 : primary ? Encoding.ASCII.GetByteCount(dir.Name) : Encoding.BigEndianUnicode.GetByteCount(dir.Name);
            int entry = 8 + nameBytes;
            if (entry % 2 == 1) entry++;
            size += entry;
        }
        return size;
    }

    private static string MakeJolietName(string raw, HashSet<string> used)
    {
        var cleaned = SanitizeName(raw, MaxNameChars);
        var candidate = cleaned;
        int counter = 1;
        while (!used.Add(candidate.ToUpperInvariant()))
        {
            var suffix = "~" + counter++;
            candidate = cleaned.Length + suffix.Length <= MaxNameChars
                ? cleaned + suffix
                : cleaned[..(MaxNameChars - suffix.Length)] + suffix;
        }
        return candidate;
    }

    private static string MakePrimaryName(string raw, bool isDirectory, HashSet<string> used)
    {
        var cleaned = SanitizeName(raw, 64);
        string baseName;
        string extension = "";
        int dot = isDirectory ? -1 : cleaned.LastIndexOf('.');
        if (dot > 0 && dot < cleaned.Length - 1)
        {
            baseName = cleaned[..dot];
            extension = cleaned[(dot + 1)..];
        }
        else
        {
            baseName = cleaned;
        }

        baseName = ToAscii(baseName).ToUpperInvariant();
        extension = ToAscii(extension).ToUpperInvariant();
        if (baseName.Length == 0) baseName = "_";
        baseName = baseName.Length > 8 ? baseName[..8] : baseName;
        extension = extension.Length > 3 ? extension[..3] : extension;
        var candidate = extension.Length > 0 ? $"{baseName}.{extension}" : baseName;

        int n = 1;
        while (!used.Add(candidate))
        {
            var suffix = "~" + n++;
            var trimmed = baseName.Length + suffix.Length <= 8 ? baseName : baseName[..(8 - suffix.Length)];
            candidate = extension.Length > 0 ? $"{trimmed}{suffix}.{extension}" : $"{trimmed}{suffix}";
        }
        return candidate;
    }

    private static string SanitizeName(string raw, int maxChars)
    {
        var builder = new StringBuilder();
        foreach (var ch in raw.Normalize(NormalizationForm.FormC))
        {
            if (ch is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' || char.IsControl(ch))
                builder.Append('_');
            else
                builder.Append(ch);
        }
        var text = builder.ToString().Trim().TrimEnd('.', ' ');
        if (text.Length == 0) text = "_";
        if (text.Length > maxChars) text = text[..maxChars];
        return text;
    }

    private static string ToAscii(string value)
    {
        var chars = value.Select(c => c <= 0x7F && char.IsLetterOrDigit(c) ? c : '_').ToArray();
        var text = new string(chars).Trim('_');
        return text.Length == 0 ? "_" : text;
    }
}
