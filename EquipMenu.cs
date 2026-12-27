using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;
using Reloaded.Memory.SigScan.ReloadedII.Interfaces;

namespace CostumeFramework;

// Equipment type 4 is the outfit row. The game draws it through its own accessory code
// (no stats, no compare arrow) with the framework's Clothes label and icon swapped in.
internal sealed unsafe class EquipMenu(Func<WardrobeInventory> inventory, Selection selection, string spritePath)
{
    private const ushort OutfitType = 4, AccessoryType = 3, AccessoryItemType = 3;
    private const int Flags = 0x28, MemberIndex = 0x3C, TypeIndex = 0x3E, ListOffset = 0x40, ListCursor = 0x42;
    private const int Party = 0x52, Items = 0x66, ItemCount = 0x1462, Sprites = 0x1E48;
    private const int ListFlag = 0x1, DescriptionFlag = 0x40, MaxItems = (ItemCount - Items) / 4;
    private const int LabelSlot = 0x3A + AccessoryType, IconSlot = 0x25, TimesSlot = 0x15;
    private const float RowHeight = 22f;
    private const int SprReady = 5, FieldUnitSize = 0x790;

    private IHook<Display> _display = null!;
    private IHook<DrawRow> _drawRow = null!;
    private IHook<DrawItem> _drawItem = null!;
    private IHook<SetupItems> _setupItems = null!;
    private IHook<ChangeEquipped> _change = null!;
    private IHook<ItemName> _itemName = null!;
    private IHook<DrawNumber> _drawNumber = null!;
    private IHook<DescribeItem>? _describe;
    private IAsmHook _rowCount = null!, _touchRows = null!;
    private RegisterSpr _registerSpr = null!;
    private GetSprite _getSprite = null!;
    private InField _inField = null!;
    private ReloadModel _reloadModel = null!;
    private PlaySound _playSound = null!;
    private ItemType _itemType = null!;
    private IsFemc _isFemc = null!;
    private RegisterMessages? _registerMessages;
    private DrawMessage? _drawMessage;
    private Action<string> _log = _ => { };
    private long _unitsStart, _unitsEnd;

    private nint _spr, _label, _icon, _blank;
    private bool _sprFailed;
    private short _carrier;
    private nint _name;
    private bool _hideNumber;
    private Costume?[] _rows = [null];
    private readonly Dictionary<string, nint> _names = new();
    private readonly Dictionary<ulong, int> _messageOf = new();
    private WardrobeInventory? _described;
    private int _messageFile = -1, _message = -1, _registrations;

    internal void Install(IStartupScanner scanner, IReloadedHooks hooks, long module, Action<string> log)
    {
        _log = log;
        var sigs = new (string Name, string Pattern, int Offset)[]
        {
            ("display", "4C 8B DC 49 89 5B 18 49 89 73 20 55 57 41 54 41 55 41 57 48 8D 6C 24 90 48 81 EC 70 01 00 00 45 0F 29 43 A8", 0),
            ("row", "48 8B C4 48 89 58 18 55 56 57 41 54 41 55 41 56 41 57 48 81 EC 10 01 00 00 44 0F B7 B4 24 78 01 00 00", 0),
            ("item", "48 8B C4 53 55 56 57 41 55 41 56 41 57 48 81 EC 00 01 00 00 0F 29 70 B8 4C 8B F9", 0),
            ("item list", "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 54 41 55 41 56 41 57 48 83 EC 20 48 8B F1 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 0F BF 46 3C", 0),
            ("change", "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 56 41 57 48 83 EC 20 48 8B D9 4C 8B F2 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 0F BF 43 3C", 0),
            ("row loop", "66 83 FB 04 7C ?? 44 39 25", 3),
            ("row count", "44 8B C6 8B D6 44 89 74 24 20 E8", 0),
            ("touch rows", "66 89 74 24 28 49 8B CD 0F 11 45 AF 66 44 89 64 24 20 E8", 0),
            ("item name", "41 0F B7 CD E8 ?? ?? ?? ?? 48 8D 15 ?? ?? ?? ?? 48 8B C8 0F B6 84 BA", 4),
            ("number", "48 8B C4 55 53 56 57 48 8D 68 88 48 81 EC 58 01 00 00 0F 29 70 B8 44 0F 29 40 98 44 0F 29 48 88", 0),
            ("register spr", "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 48 8B D9 48 8B F2 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 8B 15", 0),
            ("get sprite", "48 89 5C 24 08 57 48 83 EC 20 48 8B D9 8B FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 8B 15 ?? ?? ?? ?? 48 8D 0D", 0),
            ("in field", "48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? E8 ?? ?? ?? ?? 83 F8 08 74 11", 0),
            ("reload model", "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 40 8B F9 48 8D 0D", 0),
            ("sound", "41 B9 07 00 00 00 45 33 C0 33 C9 41 8D 51 FC E8 ?? ?? ?? ?? B8 01 00 00 00", 15),
            ("field units", "48 8D 05 ?? ?? ?? ?? 4C 8D 05 ?? ?? ?? ?? 48 83 78 E8 00", 0),
            ("item type", "40 53 48 83 EC 20 48 0F BF D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 6B CB 38 8B 04 01", 0),
            ("is femc", "48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B6 05 ?? ?? ?? ?? C1 E8 07 48 83 C4 28", 0),
            ("describe", "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 60 0F B7 D9 0F 29 74 24 50 48 8D 0D ?? ?? ?? ?? 0F 28 F3", 0),
            ("message text", "C7 44 24 30 01 00 00 00 89 44 24 28 8B 84 24 98 00 00 00 0F 5B C9 89 44 24 20 0F 5B C0 E8", 29),
            ("register messages", "48 89 C1 E8 ?? ?? ?? ?? 48 63 CB 48 8D 7F 08 FF C3 41 89 04 8E 83 FB 09", 3),
        };
        string[] descriptionSigs = ["describe", "message text", "register messages"];

        var found = new Dictionary<string, long>();
        int left = sigs.Length;
        foreach (var (name, pattern, offset) in sigs)
        {
            scanner.AddMainModuleScan(pattern, result =>
            {
                lock (found)
                {
                    if (result.Found)
                        found[name] = module + result.Offset + offset;
                    else if (descriptionSigs.Contains(name))
                        log($"Equip menu: could not find {name}, outfit descriptions are off.");
                    else
                        log($"Equip menu: could not find {name}, the outfit row is off.");
                    if (--left == 0 && sigs.All(sig => found.ContainsKey(sig.Name) || descriptionSigs.Contains(sig.Name)))
                        Hook(hooks, found, log);
                }
            });
        }
    }

    private void Hook(IReloadedHooks hooks, Dictionary<string, long> at, Action<string> log)
    {
        // Five rows on the overview, in the row cursor and in the mouse grid.
        // The hook jump can take more than 5 bytes, so each patch replaces a fixed span and redoes what it covers.
        WriteByte(at["row loop"], 5);
        _rowCount = hooks.CreateAsmHook(["use64", "mov edx, 5", "mov r8d, 5", "mov [rsp+0x20], r14d"],
            at["row count"], AsmHookBehaviour.DoNotExecuteOriginal, 10).Activate();
        _touchRows = hooks.CreateAsmHook(["use64", "mov word [rsp+0x28], 5", "mov rcx, r13"],
            at["touch rows"], AsmHookBehaviour.DoNotExecuteOriginal, 8).Activate();

        long units = at["field units"];
        _unitsStart = units + 7 + *(int*)(units + 3);
        _unitsEnd = units + 14 + *(int*)(units + 10);

        _registerSpr = hooks.CreateWrapper<RegisterSpr>(at["register spr"], out _);
        _getSprite = hooks.CreateWrapper<GetSprite>(at["get sprite"], out _);
        _inField = hooks.CreateWrapper<InField>(at["in field"], out _);
        _reloadModel = hooks.CreateWrapper<ReloadModel>(at["reload model"], out _);
        _playSound = hooks.CreateWrapper<PlaySound>(CallTarget(at["sound"]), out _);
        _itemType = hooks.CreateWrapper<ItemType>(at["item type"], out _);
        _isFemc = hooks.CreateWrapper<IsFemc>(at["is femc"], out _);
        if (at.ContainsKey("describe") && at.ContainsKey("message text") && at.ContainsKey("register messages"))
        {
            _registerMessages = hooks.CreateWrapper<RegisterMessages>(CallTarget(at["register messages"]), out _);
            _drawMessage = hooks.CreateWrapper<DrawMessage>(CallTarget(at["message text"]), out _);
            _describe = hooks.CreateHook<DescribeItem>(DescribeOutfit, at["describe"]).Activate();
        }

        _itemName = hooks.CreateHook<ItemName>(GetItemName, Unthunk(CallTarget(at["item name"]))).Activate();
        _drawNumber = hooks.CreateHook<DrawNumber>(DrawAmount, at["number"]).Activate();
        _setupItems = hooks.CreateHook<SetupItems>(BuildList, at["item list"]).Activate();
        _change = hooks.CreateHook<ChangeEquipped>(Equip, at["change"]).Activate();
        _drawItem = hooks.CreateHook<DrawItem>(DrawListRow, at["item"]).Activate();
        _drawRow = hooks.CreateHook<DrawRow>(DrawTypeRow, at["row"]).Activate();
        _display = hooks.CreateHook<Display>(DrawMenu, at["display"]).Activate();
        log("Outfit row added to the Equip menu.");
    }

    private void DrawMenu(nint info)
    {
        LoadSprites();
        if (TypeOf(info) != OutfitType)
        {
            _display.OriginalFunction(info);
            return;
        }

        // With the list open the game describes the hovered carrier item, which is swapped for the outfit's message.
        // With it closed it would describe a fifth equipment slot that doesn't exist.
        LoadDescriptions();
        int* flags = (int*)(info + Flags);
        int saved = *flags;
        _message = (saved & ListFlag) != 0 ? MessageFor(info) : -1;
        if (_message < 0)
            *flags = saved & ~DescriptionFlag;
        try
        {
            _display.OriginalFunction(info);
        }
        finally
        {
            *flags = saved;
            _message = -1;
        }
    }

    private void DescribeOutfit(ushort item, int x, int y, float z, uint colour, int sixth, int seventh)
    {
        if (_message < 0)
            _describe!.OriginalFunction(item, x, y, z, colour, sixth, seventh);
        else
            _drawMessage!(x, y, z, colour, sixth, seventh, 1, _messageFile, _message);
    }

    private int MessageFor(nint info)
    {
        int index = *(short*)(info + ListOffset) + *(short*)(info + ListCursor);
        if (_messageFile < 0 || (uint)index >= (uint)_rows.Length)
            return -1;
        if (_rows[index] is not Costume outfit)
            return 0;
        return _messageOf.TryGetValue(outfit.Id, out int message) ? message : -1;
    }

    // Registered with the game's message manager like its help files; the file has to stay allocated
    private void LoadDescriptions()
    {
        WardrobeInventory current = inventory();
        if (_registerMessages == null || current.Costumes.Length == 0 || ReferenceEquals(current, _described))
            return;
        _described = current;
        if (current.Costumes.All(outfit => _messageOf.ContainsKey(outfit.Id)) || _registrations >= 4)
            return;

        var texts = new List<byte[]> { Descriptions.Encode(Descriptions.Default) };
        var messages = new Dictionary<ulong, int>();
        foreach (Costume outfit in current.Costumes)
        {
            if (messages.TryAdd(outfit.Id, texts.Count))
                texts.Add(Descriptions.Encode(Descriptions.For(outfit)));
        }
        byte[] file = Descriptions.Build(texts);
        nint data = Marshal.AllocHGlobal(file.Length);
        Marshal.Copy(file, 0, data, file.Length);
        _messageFile = _registerMessages(data);
        _registrations++;
        _messageOf.Clear();
        foreach (var (id, message) in messages)
            _messageOf[id] = message;
        _log($"Loaded {texts.Count - 1} outfit descriptions.");
    }

    private void DrawTypeRow(nint info, float x, float y, long scale, byte alpha, ushort type, nint sprite, short member, int selected, int box, int statBox)
    {
        if (type != OutfitType)
        {
            _drawRow.OriginalFunction(info, x, y, scale, alpha, type, sprite, member, selected, box, statBox);
            return;
        }

        nint label = SpriteAt(info, LabelSlot), icon = SpriteAt(info, IconSlot);
        if (_label != 0)
        {
            SetSprite(info, LabelSlot, _label);
            SetSprite(info, IconSlot, _icon);
        }
        _name = NameOf(Current(member));
        try
        {
            _drawRow.OriginalFunction(info, x, y + RowHeight, scale, alpha, AccessoryType, sprite, member, selected, box, statBox);
        }
        finally
        {
            SetSprite(info, LabelSlot, label);
            SetSprite(info, IconSlot, icon);
            _name = 0;
        }
    }

    private void DrawListRow(nint info, nint sprite, long position, long scale, byte alpha, short item, int amount, byte selected, long row, short member)
    {
        if (TypeOf(info) != OutfitType)
        {
            _drawItem.OriginalFunction(info, sprite, position, scale, alpha, item, amount, selected, row, member);
            return;
        }

        int index = *(short*)(info + ListOffset) + (short)row;
        nint icon = SpriteAt(info, IconSlot), times = SpriteAt(info, TimesSlot);
        if (_label != 0)
        {
            SetSprite(info, IconSlot, _icon);
            SetSprite(info, TimesSlot, _blank);
        }
        _name = NameOf((uint)index < (uint)_rows.Length ? _rows[index] : null);
        _hideNumber = true;
        try
        {
            _drawItem.OriginalFunction(info, sprite, position, scale, alpha, Carrier(), amount, selected, row, member);
        }
        finally
        {
            SetSprite(info, IconSlot, icon);
            SetSprite(info, TimesSlot, times);
            _name = 0;
            _hideNumber = false;
        }
    }

    private void BuildList(nint info)
    {
        if (TypeOf(info) != OutfitType)
        {
            _setupItems.OriginalFunction(info);
            return;
        }

        Character? character = CharacterOf(MemberOf(info));
        _rows = character == null ? [null] : [null, .. inventory().Costumes.Where(outfit => outfit.Owner == character)];
        int count = Math.Min(_rows.Length, MaxItems);
        short carrier = Carrier();
        for (int i = 0; i < count; i++)
        {
            *(short*)(info + Items + i * 4) = carrier;
            *(short*)(info + Items + i * 4 + 2) = 1;
        }
        *(short*)(info + ItemCount) = (short)count;
    }

    private long Equip(nint info, int* state)
    {
        if (TypeOf(info) != OutfitType)
            return _change.OriginalFunction(info, state);

        short member = MemberOf(info);
        Character? character = CharacterOf(member);
        int index = *(short*)(info + ListOffset) + *(short*)(info + ListCursor);
        if (character == null || (uint)index >= (uint)_rows.Length)
            return 0;

        Costume? outfit = _rows[index];
        if (selection.For(character) == outfit?.Id)
            return 0;

        selection.Equip(character, outfit);
        if (_inField() == 0)
        {
            *state = 9;
        }
        else if (HasFieldUnit(member))
        {
            _reloadModel(member);
            *state = 0xE;
        }
        _playSound(0, 3, 0, 7);
        return 1;
    }

    private nint GetItemName(short item) => _name != 0 ? _name : _itemName.OriginalFunction(item);

    private void DrawAmount(long position, long colourIndex, uint colour, int number, long fifth, long sixth)
    {
        if (!_hideNumber)
            _drawNumber.OriginalFunction(position, colourIndex, colour, number, fifth, sixth);
    }

    private void LoadSprites()
    {
        if (_label != 0 || _sprFailed)
            return;

        if (_spr == 0)
        {
            try
            {
                byte[] file = File.ReadAllBytes(spritePath);
                nint data = Marshal.AllocHGlobal(file.Length);
                Marshal.Copy(file, 0, data, file.Length);
                _spr = _registerSpr(Marshal.StringToHGlobalAnsi("cfw_outfit.spr"), data);
            }
            catch (IOException)
            {
                _sprFailed = true;
            }
            return;
        }

        if (*(short*)_spr != SprReady)
            return;
        _icon = _getSprite(_spr, 1);
        _blank = _getSprite(_spr, 2);
        _label = _getSprite(_spr, 0);
    }

    // The protagonist always has a field unit; party members only when following in the field
    private bool HasFieldUnit(short member)
    {
        if (member == 1)
            return true;
        for (long unit = _unitsStart; unit < _unitsEnd; unit += FieldUnitSize)
        {
            if (*(long*)(unit - 0x18) != 0 && *(long*)unit != 0 && *(short*)(unit + 0x712) == member)
                return true;
        }
        return false;
    }

    private short Carrier()
    {
        if (_carrier != 0)
            return _carrier;
        for (short item = 0x400; item < 0x500; item++)
        {
            if (_itemType(item) == AccessoryItemType)
                return _carrier = item;
        }
        return _carrier = 0x401;
    }

    private Costume? Current(short member)
    {
        Character? character = CharacterOf(member);
        if (character == null || selection.For(character) is not ulong id)
            return null;
        return inventory().Costumes.FirstOrDefault(outfit => outfit.Owner == character && outfit.Id == id);
    }

    private Character? CharacterOf(short member)
    {
        int id = member == 1 && _isFemc() != 0 ? 0x63 : member;
        string model = $"bc{id:x3}";
        return Character.Party.FirstOrDefault(character => character.Model == model);
    }

    private nint NameOf(Costume? outfit)
    {
        string name = outfit?.Name ?? "Default";
        if (!_names.TryGetValue(name, out nint text))
        {
            string ascii = new(name.Select(c => c is >= ' ' and <= '~' ? c : '?').ToArray());
            _names[name] = text = Marshal.StringToHGlobalAnsi(ascii);
        }
        return text;
    }

    private static ushort TypeOf(nint info) => *(ushort*)(info + TypeIndex);
    private static short MemberOf(nint info) => *(short*)(info + Party + *(short*)(info + MemberIndex) * 2);
    private static nint SpriteAt(nint info, int slot) => *(nint*)(info + Sprites + slot * 8);
    private static void SetSprite(nint info, int slot, nint sprite) => *(nint*)(info + Sprites + slot * 8) = sprite;
    private static long CallTarget(long call) => call + 5 + *(int*)(call + 1);

    // Some natives are reached through a jmp stub
    private static long Unthunk(long address)
    {
        while (*(byte*)address == 0xE9)
            address = CallTarget(address);
        return address;
    }

    private static void WriteByte(long address, byte value)
    {
        VirtualProtect((nint)address, 1, 0x40, out uint old);
        *(byte*)address = value;
        VirtualProtect((nint)address, 1, old, out _);
    }

    [DllImport("kernel32.dll")]
    private static extern bool VirtualProtect(nint address, nuint size, uint protect, out uint old);

    [Function(CallingConventions.Microsoft)] private delegate void Display(nint info);
    [Function(CallingConventions.Microsoft)] private delegate void DrawRow(nint info, float x, float y, long scale, byte alpha, ushort type, nint sprite, short member, int selected, int box, int statBox);
    [Function(CallingConventions.Microsoft)] private delegate void DrawItem(nint info, nint sprite, long position, long scale, byte alpha, short item, int amount, byte selected, long row, short member);
    [Function(CallingConventions.Microsoft)] private delegate void SetupItems(nint info);
    [Function(CallingConventions.Microsoft)] private delegate long ChangeEquipped(nint info, int* state);
    [Function(CallingConventions.Microsoft)] private delegate nint ItemName(short item);
    [Function(CallingConventions.Microsoft)] private delegate void DrawNumber(long position, long colourIndex, uint colour, int number, long fifth, long sixth);
    [Function(CallingConventions.Microsoft)] private delegate nint RegisterSpr(nint name, nint data);
    [Function(CallingConventions.Microsoft)] private delegate nint GetSprite(nint spr, int index);
    [Function(CallingConventions.Microsoft)] private delegate long InField();
    [Function(CallingConventions.Microsoft)] private delegate void ReloadModel(short member);
    [Function(CallingConventions.Microsoft)] private delegate int PlaySound(int a, int b, int c, int d);
    [Function(CallingConventions.Microsoft)] private delegate int ItemType(short item);
    [Function(CallingConventions.Microsoft)] private delegate int IsFemc();
    [Function(CallingConventions.Microsoft)] private delegate void DescribeItem(ushort item, int x, int y, float z, uint colour, int sixth, int seventh);
    [Function(CallingConventions.Microsoft)] private delegate void DrawMessage(float x, float y, float z, uint colour, int sixth, int seventh, int one, int file, int message);
    [Function(CallingConventions.Microsoft)] private delegate int RegisterMessages(nint data);
}
