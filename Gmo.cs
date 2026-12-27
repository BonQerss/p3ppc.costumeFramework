using System.Buffers.Binary;
using System.Text;

namespace CostumeFramework;

internal static class Gmo
{
    private const ushort Model = 3, Bone = 4, Part = 5, Arrays = 7, Material = 8, Motion = 11, FCurve = 12, Tail = 0xFFFF;
    private const ushort BoneParent = 0x8041, FrameLoop = 0x80B1, FrameRate = 0x80B2, Animate = 0x80B3, Helper = 0x80F1;
    private const uint IndexMask = 0xFFF;

    // A weapon set replaces every motion and brings its weapon bones; otherwise only motions the outfit lacks are added.
    internal static byte[] Merge(byte[] outfit, byte[] source, bool weaponSet)
    {
        var (header, file) = Load(outfit);
        Chunk model = ModelOf(file);
        Chunk basis = ModelOf(Load(source).Chunks);
        var own = model.Find(Motion).ToList();
        var motions = basis.Find(Motion).ToList();
        int keep = weaponSet ? 0 : own.Count;
        if (motions.Count <= keep)
            return outfit;

        var bones = model.Find(Bone).ToList();
        var sourceBones = basis.Find(Bone).ToList();
        int[] boneMap = weaponSet ? AttachBones(model, bones, sourceBones) : Map(sourceBones, bones);
        if (boneMap.All(index => index < 0))
            throw new InvalidDataException("The costume and the source pack have no compatible motion skeleton.");

        var shared = boneMap.Where(index => index >= 0 && index < bones.Count).ToHashSet();
        var materials = own.Count > 0 ? MaterialsByCurve(own) : null;
        int[] materialMap = Map(basis.Find(Material).ToList(), model.Find(Material).ToList());
        var counts = new Dictionary<uint, int>
        {
            [Bone] = model.Find(Bone).Count(),
            [Material] = model.Find(Material).Count(),
            [Part] = model.Find(Part).Count(),
        };

        var children = model.Children!;
        if (weaponSet)
            children.RemoveAll(chunk => chunk.Type == Motion);
        int position = children.FindLastIndex(chunk => chunk.Type == Motion) + 1;
        if (position == 0)
            position = children.Count;

        for (int index = keep; index < motions.Count; index++)
        {
            Chunk motion = Retarget(motions[index], boneMap, materials, materialMap);
            int ownIndex = index < 24 ? index : index == 24 ? 13 : 21;
            if (ownIndex < own.Count)
                Fill(motion, own[ownIndex], shared);
            int curves = motion.Find(FCurve).Count();
            motion.Children!.RemoveAll(chunk => chunk.Type == Animate && IsDangling(chunk.Data!, counts, curves));
            children.Insert(position++, motion);
        }

        return Save(header, file);
    }

    private static int[] AttachBones(Chunk model, List<Chunk> bones, List<Chunk> sourceBones)
    {
        foreach (Chunk bone in bones)
            bone.Children!.RemoveAll(IsWeaponHelper);

        int[] map = Map(sourceBones, bones);
        var added = new List<Chunk>();
        for (int i = 0; i < sourceBones.Count; i++)
        {
            if (map[i] >= 0)
            {
                bones[map[i]].Children!.AddRange(sourceBones[i].Children!.Where(IsWeaponHelper).Select(chunk => chunk.Clone()));
                continue;
            }
            if (bones.Count + added.Count > IndexMask)
                throw new InvalidDataException("The costume exceeds the GMO bone count limit.");
            map[i] = bones.Count + added.Count;
            Chunk copy = sourceBones[i].Clone();
            copy.Children!.RemoveAll(chunk => chunk.Type == Helper && !IsWeaponHelper(chunk));
            added.Add(copy);
        }

        foreach (Chunk bone in added)
            foreach (Chunk parent in bone.Find(BoneParent))
                if (!Point(parent.Data!, map))
                    throw new InvalidDataException("Invalid parent chain on a weapon set bone.");
        model.Children!.InsertRange(model.Children.IndexOf(bones[^1]) + 1, added);
        return map;
    }

    private static Chunk Retarget(Chunk source, int[] boneMap, Dictionary<(string, int), List<int>>? materials, int[] materialMap)
    {
        Chunk motion = source.Clone();
        var curves = motion.Find(FCurve).ToList();
        var result = new List<Chunk>();
        foreach (Chunk child in motion.Children!)
        {
            if (child.Type != Animate)
            {
                result.Add(child);
                continue;
            }
            byte[] data = child.Data!;
            if (data.Length < 24)
                continue;

            uint target = U32(data, 8);
            int index = (int)(target & IndexMask);
            switch (target >> 16)
            {
                case Bone:
                    if (Point(data, boneMap))
                        result.Add(child);
                    break;
                case Material when materials != null:
                    int curve = U16(data, 20);
                    var key = (curve < curves.Count ? Name(curves[curve].Data!) : "", I32(data, 12));
                    if (materials.TryGetValue(key, out var targets))
                        result.AddRange(targets.Select(material => WithTarget(child, target, material)));
                    break;
                case Material:
                    if (index < materialMap.Length && materialMap[index] >= 0)
                        result.Add(WithTarget(child, target, materialMap[index]));
                    break;
                case Part:
                    break;
                default:
                    result.Add(child);
                    break;
            }
        }
        motion.Children = result;
        return motion;
    }

    // Weapon sets leave some tracks out (the bow attacks never hide the Evoker), so the outfit's own motion supplies them.
    private static void Fill(Chunk motion, Chunk own, HashSet<int> shared)
    {
        var children = motion.Children!;
        var have = Tracks(motion, Material).Select(track => (track.Index, track.Command)).ToHashSet();
        var extra = Tracks(own, Material).Where(track => have.Add((track.Index, track.Command)))
            .Concat(Tracks(own, Part))
            .Concat(Tracks(own, Bone).Where(track => !shared.Contains(track.Index)))
            .ToList();
        foreach (var track in extra)
        {
            Chunk animate = track.Animate.Clone();
            BinaryPrimitives.WriteUInt16LittleEndian(animate.Data.AsSpan(20), (ushort)children.Count(chunk => chunk.Type == FCurve));
            children.Insert(children.FindLastIndex(chunk => chunk.Type is Animate or FrameLoop or FrameRate) + 1, animate);
            int last = children.FindLastIndex(chunk => chunk.Type == FCurve);
            children.Insert(last < 0 ? children.Count : last + 1, track.Curve.Clone());
        }
    }

    // Material tracks keep the vanilla material name on their curve, which says which outfit materials take them.
    private static Dictionary<(string, int), List<int>> MaterialsByCurve(IEnumerable<Chunk> motions)
    {
        var map = new Dictionary<(string, int), List<int>>();
        foreach (var track in motions.SelectMany(motion => Tracks(motion, Material)))
        {
            if (!map.TryGetValue((track.Name, track.Command), out var list))
                map.Add((track.Name, track.Command), list = new List<int>());
            if (!list.Contains(track.Index))
                list.Add(track.Index);
        }
        return map;
    }

    private static IEnumerable<(int Index, int Command, string Name, Chunk Animate, Chunk Curve)> Tracks(Chunk motion, ushort type)
    {
        var curves = motion.Find(FCurve).ToList();
        foreach (Chunk child in motion.Find(Animate))
        {
            byte[] data = child.Data!;
            if (data.Length < 24)
                continue;
            uint target = U32(data, 8);
            int curve = U16(data, 20);
            if (target >> 16 == type && curve < curves.Count)
                yield return ((int)(target & IndexMask), I32(data, 12), Name(curves[curve].Data!), child, curves[curve]);
        }
    }

    private static bool IsDangling(byte[] data, Dictionary<uint, int> counts, int curves)
    {
        if (data.Length < 24)
            return true;
        uint target = U32(data, 8);
        return U16(data, 20) >= curves || (counts.TryGetValue(target >> 16, out int count) && (target & IndexMask) >= count);
    }

    private static bool Point(byte[] data, int[] map)
    {
        uint target = U32(data, 8);
        int index = (int)(target & IndexMask);
        if (target >> 16 != Bone)
            return true;
        if (index >= map.Length || map[index] < 0)
            return false;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), (target & ~IndexMask) | (uint)map[index]);
        return true;
    }

    private static Chunk WithTarget(Chunk animate, uint target, int index)
    {
        Chunk copy = animate.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(copy.Data.AsSpan(8), (target & ~IndexMask) | (uint)index);
        return copy;
    }

    private static bool IsWeaponHelper(Chunk chunk) => chunk.Type == Helper && chunk.Data is { Length: >= 24 } data &&
        data.AsSpan(8, 10).SequenceEqual("per3Helper"u8) && I32(data, 20) is 104 or 105 or 106 or 500 or 501;

    private static int[] Map(List<Chunk> source, List<Chunk> destination)
    {
        var byName = destination.Select((chunk, index) => (Name: Name(chunk.Head), Index: index))
            .GroupBy(pair => pair.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => new Queue<int>(group.Select(pair => pair.Index)), StringComparer.OrdinalIgnoreCase);
        return source.Select(chunk => byName.TryGetValue(Name(chunk.Head), out var matches) &&
            matches.TryDequeue(out int index) && index <= IndexMask ? index : -1).ToArray();
    }

    private static string Name(byte[] bytes)
    {
        int end = Math.Min(U16(bytes, 2), bytes.Length);
        if (end <= 16)
            return "";
        var text = bytes.AsSpan(16, end - 16);
        int zero = text.IndexOf((byte)0);
        return Encoding.ASCII.GetString(zero < 0 ? text : text[..zero]);
    }

    private static (byte[] Header, List<Chunk> Chunks) Load(byte[] bytes)
    {
        if (bytes.Length < 24 || !bytes.AsSpan(0, 4).SequenceEqual("OMG."u8))
            throw new InvalidDataException("The file is not a Persona Portable GMO.");
        return (bytes[..16], Parse(bytes, 16, bytes.Length));
    }

    private static Chunk ModelOf(List<Chunk> file)
    {
        Chunk? model = file.FirstOrDefault()?.Find(Model).FirstOrDefault();
        if (model == null)
            throw new InvalidDataException("The GMO contains no model.");
        if (!model.Find(Bone).Any())
            throw new InvalidDataException("The GMO contains no skeleton.");
        return model;
    }

    private static List<Chunk> Parse(byte[] data, int offset, int end)
    {
        var list = new List<Chunk>();
        while (offset + 8 <= end)
        {
            ushort type = U16(data, offset);
            int size = I32(data, offset + 4);
            if (size < 8 || size > end - offset)
                break;

            if ((type & 0x8000) != 0 || type is Arrays or FCurve)
                list.Add(new Chunk(type, data[offset..(offset + size)], null));
            else
            {
                int head = Math.Max(8, (int)U16(data, offset + 2));
                if (head > size)
                    throw new InvalidDataException("Invalid GMO chunk header.");
                list.Add(new Chunk(type, data[offset..(offset + head)], Parse(data, offset + head, offset + size)));
            }
            offset += size;
        }

        if (offset < end)
            list.Add(new Chunk(Tail, data[offset..end], null));
        return list;
    }

    private static byte[] Save(byte[] header, List<Chunk> chunks)
    {
        using var stream = new MemoryStream();
        stream.Write(header);
        foreach (Chunk chunk in chunks)
            Write(stream, chunk);
        return stream.ToArray();

        static void Write(MemoryStream stream, Chunk chunk)
        {
            if (chunk.Children == null)
            {
                stream.Write(chunk.Data);
                return;
            }

            long start = stream.Position;
            stream.Write(chunk.Head);
            foreach (Chunk child in chunk.Children)
                Write(stream, child);
            long end = stream.Position;
            stream.Position = start + 4;
            Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(size, checked((int)(end - start)));
            stream.Write(size);
            stream.Position = end;
        }
    }

    private static ushort U16(byte[] data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
    private static uint U32(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    private static int I32(byte[] data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));

    // Containers keep their header in Head; leaves keep their whole bytes in Head too, so Data is Head for them.
    private sealed class Chunk(ushort type, byte[] head, List<Chunk>? children)
    {
        public ushort Type { get; } = type;
        public byte[] Head { get; } = head;
        public List<Chunk>? Children { get; set; } = children;
        public byte[]? Data => Children == null ? Head : null;

        public IEnumerable<Chunk> Find(ushort type) => Children?.Where(chunk => chunk.Type == type) ?? Enumerable.Empty<Chunk>();

        public Chunk Clone() => new(Type, Head.ToArray(), Children?.Select(chunk => chunk.Clone()).ToList());
    }
}
