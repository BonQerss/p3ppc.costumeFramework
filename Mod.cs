using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using CriFs.V2.Hook.Interfaces;
using PAK.Stream.Emulator.Interfaces;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
using Reloaded.Memory.SigScan.ReloadedII.Interfaces;
using Reloaded.Mod.Interfaces;
using Reloaded.Mod.Interfaces.Internal;
using HooksApi = Reloaded.Hooks.ReloadedII.Interfaces.IReloadedHooks;

namespace CostumeFramework;

public sealed unsafe class Mod : IMod
{
    internal const string Id = "p3ppc.costumeFramework";
    private const string LoadFileSignature =
        "48 89 6C 24 20 56 57 41 56 48 81 EC 30 02 00 00 48 8B 05 ?? ?? ?? ?? 48 31 E0 48 89 84 24 20 02 00 00 48 89 CD 41 89 D6 48 8D 0D ?? ?? ?? ?? E8";
    // Clears the known enemy affinities, only on a new game
    private const string NewGameSignature =
        "48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 33 D2 48 8D 05 ?? ?? ?? ?? 8D 4A 06";

    private IModLoader _loader = null!;
    private ILogger _logger = null!;
    private IHook<LoadFile>? _loadFile;
    private IHook<NewGame>? _newGame;
    private EquipMenu? _equipMenu;
    private bool _modelsReady;
    private WardrobeInventory _inventory = WardrobeInventory.Empty;
    private Selection _selection = null!;

    public void StartEx(IModLoaderV1 loader, IModConfigV1 config)
    {
        _loader = (IModLoader)loader;
        _logger = (ILogger)loader.GetLogger();
        var cri = Controller<ICriFsRedirectorApi>();
        var pak = Controller<IPakEmulator>();
        var hooks = Controller<HooksApi>();
        var scanner = Controller<IStartupScanner>();
        if (cri == null || pak == null || hooks == null || scanner == null)
        {
            Log("Required controllers from CRI, PAK Emulator, Reloaded Hooks, and Startup Scanner must be loaded.");
            return;
        }

        string directory = _loader.GetModConfigDirectory(config.ModId);
        Directory.CreateDirectory(directory);
        _selection = new Selection(Log);
        foreach (string old in new[] { "Wardrobe.json", "SaveWardrobes.json" })
        {
            try
            {
                File.Delete(Path.Combine(directory, old));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        var packs = new PackCompiler(cri, pak, directory, Log);
        cri.AddUnbindCallback(_ => Volatile.Write(ref _inventory, WardrobeInventory.Empty));
        cri.AddBindCallback(context =>
        {
            try
            {
                Provider[] providers = Providers();
                Log(providers.Length == 0 ? "No contributed costume packs enabled." : $"Active costume packs: {string.Join(", ", providers.Select(pack => pack.Name))}.");
                var costumes = Catalog.Discover(providers, Log);
                Volatile.Write(ref _inventory, packs.Bind(context, costumes));
            }
            catch (Exception exception)
            {
                Volatile.Write(ref _inventory, WardrobeInventory.Empty);
                Log($"Could not refresh the wardrobe. {exception.Message}");
            }
        });

        long module = Process.GetCurrentProcess().MainModule!.BaseAddress.ToInt64();
        scanner.AddMainModuleScan(LoadFileSignature, result =>
        {
            if (!result.Found)
            {
                Log("This P3P executable has no recognized character file loader.");
                return;
            }
            _loadFile = hooks.CreateHook<LoadFile>(LoadWithWardrobe, module + result.Offset);
            _loadFile.Activate();
            Volatile.Write(ref _modelsReady, true);
            Log("Costume model loader ready.");
        });
        scanner.AddMainModuleScan(Selection.Signature, result =>
        {
            if (!result.Found)
            {
                Log("Could not find the party save data, outfits can't be equipped.");
                return;
            }
            _selection.Attach(module + result.Offset);
        });
        scanner.AddMainModuleScan(NewGameSignature, result =>
        {
            if (!result.Found)
            {
                Log("Could not find the new game reset, new games may keep old outfits.");
                return;
            }
            _newGame = hooks.CreateHook<NewGame>(OnNewGame, module + result.Offset).Activate();
        });
        string sprite = Path.Combine(_loader.GetDirectoryForModId(Id), "Sprites", "outfit.spr");
        _equipMenu = new EquipMenu(() => Volatile.Read(ref _modelsReady) ? Volatile.Read(ref _inventory) : WardrobeInventory.Empty, _selection, sprite);
        _equipMenu.Install(scanner, hooks, module, Log);
    }

    private Provider[] Providers()
    {
        var active = _loader.GetActiveMods().Select(mod => mod.Generic).ToArray();
        var providers = active.Where(mod => mod.ModDependencies.Contains(Id, StringComparer.OrdinalIgnoreCase))
            .ToDictionary(mod => mod.ModId, mod => new Provider(mod.ModId, mod.ModName, _loader.GetDirectoryForModId(mod.ModId)),
                StringComparer.OrdinalIgnoreCase);
        var loaded = active.Select(mod => mod.ModId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string id in _loader.GetAppConfig().EnabledMods)
        {
            if (loaded.Contains(id))
                continue;
            try
            {
                string directory = _loader.GetDirectoryForModId(id);
                string path = Path.Combine(directory, "ModConfig.json");
                if (!File.Exists(path))
                    continue;

                using JsonDocument config = JsonDocument.Parse(File.ReadAllText(path));
                JsonElement mod = config.RootElement;
                if (!mod.TryGetProperty("ModDependencies", out JsonElement dependencies) ||
                    dependencies.ValueKind != JsonValueKind.Array ||
                    !dependencies.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String &&
                        string.Equals(value.GetString(), Id, StringComparison.OrdinalIgnoreCase)))
                    continue;
                providers.TryAdd(id, new Provider(id, mod.GetProperty("ModName").GetString() ?? id, directory));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or ArgumentException)
            {
                Log($"Could not check the enabled pack {id}. {exception.Message}");
            }
        }

        return providers.Values.ToArray();
    }

    private nint LoadWithWardrobe(byte* path, int mode)
    {
        if (path != null && *path is (byte)'m' or (byte)'M')
        {
            var routes = Volatile.Read(ref _inventory).Routes;
            if (routes.Count != 0)
            {
                string route = Marshal.PtrToStringAnsi((nint)path)!.Replace('\\', '/');
                if (routes.TryGetValue(route, out BoundRoute? bound) &&
                    _selection.For(bound.Owner) is ulong id && bound.Aliases.TryGetValue(id, out byte[]? alias))
                {
                    fixed (byte* custom = alias)
                        return _loadFile!.OriginalFunction(custom, mode);
                }
            }
        }

        return _loadFile!.OriginalFunction(path, mode);
    }

    private void OnNewGame()
    {
        _newGame!.OriginalFunction();
        _selection.NewGame();
    }

    private T? Controller<T>() where T : class =>
        _loader.GetController<T>()?.TryGetTarget(out T? target) == true ? target : null;

    private void Log(string message) => _logger.WriteLine($"[Costume Framework] {message}", Color.LightSkyBlue);

    [Function(CallingConventions.Microsoft)]
    private delegate nint LoadFile(byte* path, int mode);

    [Function(CallingConventions.Microsoft)]
    private delegate void NewGame();

    public void Suspend() { }
    public void Resume() { }
    public void Unload() { }
    public bool CanUnload() => false;
    public bool CanSuspend() => false;
    public Action Disposing => static () => { };
}





