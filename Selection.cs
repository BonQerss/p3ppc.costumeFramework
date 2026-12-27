namespace CostumeFramework;

// Outfits live in the save itself. Every party record has 0x30 bytes after its equipment that the game
// saves and loads (chunk N04) but never uses. The protagonist has no record, so theirs goes in Yukari's.
internal sealed unsafe class Selection(Action<string> log)
{
    // The save loader's N04 handler: lea rdx, [image base], then movups [rcx + rdx + block], with rcx = (member - 1) * 0x118
    internal const string Signature =
        "83 FF 30 0F 85 ?? ?? ?? ?? 0F 10 03 48 8D 15 ?? ?? ?? ?? 48 8B C6 48 C1 E8 08 48 69 C8 18 01 00 00 0F 11 84 11";
    private const int RecordSize = 0x118, MemberSlot = 0x24, ProtagonistSlot = 0x1C;

    private byte* _blocks;

    internal void Attach(long handler)
    {
        long image = handler + 0x13 + *(int*)(handler + 0x0F);
        _blocks = (byte*)(image + *(int*)(handler + 0x25));
    }

    internal ulong? For(Character character)
    {
        ulong* slot = Slot(character);
        return slot == null || *slot == 0 ? null : *slot;
    }

    internal void Equip(Character character, Costume? costume)
    {
        ulong* slot = Slot(character);
        if (slot == null)
            return;
        *slot = costume?.Id ?? 0;
        log($"{character.Name} equipped {costume?.Name ?? "the armor appearance"}.");
    }

    // A new game keeps the party records of the last loaded save
    internal void NewGame()
    {
        foreach (Character character in Character.Party)
        {
            ulong* slot = Slot(character);
            if (slot != null)
                *slot = 0;
        }
    }

    private ulong* Slot(Character character)
    {
        if (_blocks == null)
            return null;
        int member = character.Member;
        return member == 1 ? (ulong*)(_blocks + RecordSize + ProtagonistSlot)
            : (ulong*)(_blocks + (member - 1) * RecordSize + MemberSlot);
    }
}
