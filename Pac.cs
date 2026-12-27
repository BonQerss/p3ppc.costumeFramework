using System.Buffers.Binary;
using System.Text;

namespace CostumeFramework;

internal sealed record PackEntry(string Name, byte[] Data);

internal static class Pac
{
    private const int HeaderSize = 256;
    private const int NameSize = 252;
    private const int Alignment = 64;

    internal static List<PackEntry> Read(byte[] data)
    {
        var entries = new List<PackEntry>();
        int offset = 0;
        while (offset <= data.Length - HeaderSize)
        {
            var header = data.AsSpan(offset, HeaderSize);
            int nameLength = header[..NameSize].IndexOf((byte)0);
            if (nameLength == 0)
                return entries;
            if (nameLength < 0)
                nameLength = NameSize;
            int length = BinaryPrimitives.ReadInt32LittleEndian(header[NameSize..]);
            offset += HeaderSize;
            if (length < 0 || length > data.Length - offset)
                throw new InvalidDataException("A PAC entry extends past its archive.");

            entries.Add(new PackEntry(Encoding.ASCII.GetString(header[..nameLength]), data.AsSpan(offset, length).ToArray()));
            offset += checked((length + Alignment - 1) & -Alignment);
        }

        if (entries.Count == 0 || offset > data.Length)
            throw new InvalidDataException("Invalid PAC archive.");
        return entries;
    }

    internal static void Write(Stream stream, IEnumerable<PackEntry> entries)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        Span<byte> padding = stackalloc byte[Alignment];
        padding.Clear();
        foreach (PackEntry entry in entries)
        {
            header.Clear();
            if (entry.Name.Length > NameSize)
                throw new InvalidDataException($"PAC entry name is too long: {entry.Name}");
            Encoding.ASCII.GetBytes(entry.Name, header);
            BinaryPrimitives.WriteInt32LittleEndian(header[NameSize..], entry.Data.Length);
            stream.Write(header);
            stream.Write(entry.Data);
            stream.Write(padding[..((-entry.Data.Length) & (Alignment - 1))]);
        }
        header.Clear();
        stream.Write(header);
    }

    internal static int MainModelIndex(List<PackEntry> entries, string model, string stem)
    {
        string unawakened = stem.EndsWith("a", StringComparison.OrdinalIgnoreCase) && stem.Length > model.Length ? stem[..^1] : stem;
        string variant = unawakened.Split("_wp", StringSplitOptions.None)[0];
        foreach (string candidate in new[] { stem, unawakened, variant, model })
        {
            int index = entries.FindIndex(entry => Path.GetFileName(entry.Name).Equals(candidate + ".gmo", StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                return index;
        }

        var matches = entries.Select((entry, index) => (entry, index))
            .Where(pair => Path.GetExtension(pair.entry.Name).Equals(".gmo", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 1)
            return matches[0].index;
        throw new InvalidDataException($"Could not identify the main GMO in {stem}.pac.");
    }
}
