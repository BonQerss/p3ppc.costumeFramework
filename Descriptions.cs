using System.Text;

namespace CostumeFramework;

// Outfit descriptions, compiled into a message file laid out like the game's own datAccessoryHelp.bmd
internal static class Descriptions
{
    internal const string Default = "Clothes that go with the\nequipped armor.";
    private const int LineWidth = 28, MaxText = 400, HeaderSize = 0x20, DialogHeaderSize = 0x24;

    internal static string? Read(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    internal static string For(Costume outfit) => outfit.Description ??
        (outfit.StockSlot != null ? "From Persona 3 Portable." : $"Added by {outfit.ModName}.");

    // Takes P3P message text ([s]Line one[n]Line two[n][e]) or plain lines, which are wrapped like the game's descriptions
    internal static byte[] Encode(string text)
    {
        var bytes = new List<byte> { 0xF1, 0x41 };
        text = text.Replace("\r", "");
        if (text.Contains('['))
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                    continue;
                if (text[i] != '[')
                {
                    bytes.Add(Ascii(text[i]));
                    continue;
                }

                int end = text.IndexOf(']', i);
                if (end < 0)
                    break;
                string tag = text[(i + 1)..end].Trim().ToLowerInvariant();
                i = end;
                if (tag == "n")
                    bytes.Add(0x0A);
                else if (tag == "e")
                    break;
            }
        }
        else
        {
            foreach (string line in Wrap(text))
            {
                bytes.AddRange(line.Select(Ascii));
                bytes.Add(0x0A);
            }
        }

        if (bytes.Count > MaxText)
            bytes.RemoveRange(MaxText, bytes.Count - MaxText);
        bytes.Add(0);
        return bytes.ToArray();
    }

    internal static byte[] Build(IReadOnlyList<byte[]> texts)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var pointers = new List<int>();
        writer.Write(new byte[HeaderSize]);

        var dialogOffsets = new int[texts.Count];
        foreach (int i in Enumerable.Range(0, texts.Count))
        {
            writer.Write(0);
            dialogOffsets[i] = Pointer();
            writer.Write(0);
        }
        int speakers = Pointer();
        writer.Write(new byte[16]);

        for (int i = 0; i < texts.Count; i++)
        {
            Align();
            Patch(dialogOffsets[i], (int)stream.Position - HeaderSize);
            int text = (int)stream.Position + DialogHeaderSize - HeaderSize;
            writer.Write(Encoding.ASCII.GetBytes($"cfw_outfit_{i:D4}".PadRight(24, '\0')));
            writer.Write((short)1);
            writer.Write((short)-1);
            Pointer();
            writer.Write(text);
            writer.Write(texts[i].Length);
            writer.Write(texts[i]);
        }
        Align();
        Patch(speakers, (int)stream.Position - HeaderSize);

        // Each pointer is stored as half its distance from the previous one
        int relocations = (int)stream.Position, previous = HeaderSize;
        foreach (int pointer in pointers)
        {
            writer.Write((byte)((pointer - previous) >> 1));
            previous = pointer;
        }
        int size = (int)stream.Position;

        stream.Position = 0;
        writer.Write((byte)7);
        writer.Write((byte)0);
        writer.Write((short)0);
        writer.Write(size);
        writer.Write("MSG1"u8);
        writer.Write(0);
        writer.Write(relocations);
        writer.Write(size - relocations);
        writer.Write(texts.Count);
        writer.Write((short)0);
        writer.Write((short)2);
        return stream.ToArray();

        int Pointer()
        {
            pointers.Add((int)stream.Position);
            return (int)stream.Position;
        }

        void Align()
        {
            while (stream.Position % 4 != 0)
                writer.Write((byte)0);
        }

        void Patch(int at, int value)
        {
            long position = stream.Position;
            stream.Position = at;
            writer.Write(value);
            stream.Position = position;
        }
    }

    private static IEnumerable<string> Wrap(string text)
    {
        foreach (string paragraph in text.Trim().Split('\n'))
        {
            string line = "";
            foreach (string word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > LineWidth)
                {
                    yield return line;
                    line = "";
                }
                line = line.Length == 0 ? word : line + " " + word;
            }
            yield return line;
        }
    }

    private static byte Ascii(char c) => c switch
    {
        >= ' ' and <= '~' => (byte)c,
        '‘' or '’' => (byte)'\'',
        '“' or '”' => (byte)'"',
        '–' or '—' => (byte)'-',
        _ => (byte)'?'
    };
}
