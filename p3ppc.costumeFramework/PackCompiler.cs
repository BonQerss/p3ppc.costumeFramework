using System.Security.Cryptography;
using System.Text;
using CriFs.V2.Hook.Interfaces;
using PAK.Stream.Emulator.Interfaces;
using BindFile = CriFs.V2.Hook.Interfaces.ICriFsRedirectorApi.BindFileInfo;

namespace CostumeFramework;

internal sealed record WardrobeInventory(Costume[] Costumes, IReadOnlyDictionary<string, BoundRoute> Routes)
{
    internal static readonly WardrobeInventory Empty = new(Array.Empty<Costume>(), new Dictionary<string, BoundRoute>());
}

internal sealed record BoundRoute(Character Owner, IReadOnlyDictionary<ulong, byte[]> Aliases);

internal sealed record Template(string Stamp, string? Key, string? ModId, Func<byte[]> Read);

internal sealed class PackCompiler(ICriFsRedirectorApi cri, IPakEmulator pak, string directory, Action<string> log)
{
    private const int CacheVersion = 2;
    // These rebuild every protagonist pack, so they never count as an outfit replacement.
    private static readonly string[] MotionMods = { "p3ppc.fesfusionspells", "p3ppc.fesfusionspellanimations" };
    private readonly string _cache = Path.Combine(directory, "Cache");

    internal WardrobeInventory Bind(ICriFsRedirectorApi.BindContext context, Costume[] contributed)
    {
        DeleteOldBuilds();
        var archives = ReadArchives();
        var costumes = StockWardrobe.Discover(archives.Keys).OrderBy(costume => costume.Id).Concat(contributed).ToArray();
        var modsByCharacter = costumes.ToLookup(costume => costume.Owner);
        var templates = WithOverrides(context, archives);
        var byPath = templates.Keys.ToDictionary(route => route.Path, StringComparer.OrdinalIgnoreCase);
        var overlays = FindOverlays();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usable = new HashSet<ulong>();
        var routes = new Dictionary<string, BoundRoute>(StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(_cache);

        (ModelRoute? Route, byte[] Bytes) last = (null, Array.Empty<byte>());
        int installed = 0;
        foreach (ModelRoute weapon in templates.Keys.Where(route => route.WeaponSet).ToArray())
        {
            try
            {
                if (templates[weapon].Key is not string key || InstalledOutfit(weapon) is not ModelRoute outfit)
                    continue;
                string file = Cached($"{Stamp(outfit)}|{Stamp(weapon)}", ".pac", () => Compose(weapon, Body(outfit)));
                context.RelativePathToFileMap[key].Add(Bound(file));
                installed++;
            }
            catch (Exception exception) when (IsAssetError(exception))
            {
                log($"Could not put the installed outfit on {weapon.Path}. {exception.Message}");
            }
        }
        if (installed > 0)
            log($"Put installed outfits on {installed} weapon packs.");

        foreach (ModelRoute route in templates.Keys.OrderBy(route => route.Path, StringComparer.Ordinal))
        {
            var aliases = new Dictionary<ulong, byte[]>();
            foreach (Costume costume in modsByCharacter[route.Owner])
            {
                try
                {
                    string file;
                    if (costume.StockSlot is string slot)
                    {
                        ModelRoute? existing = StockWardrobe.FindModel(byPath, route, slot, keepWeapon: true);
                        if (existing != null && (existing == route || route.WeaponSet))
                        {
                            aliases.Add(costume.Id, RouteBytes(existing.Path));
                            usable.Add(costume.Id);
                            continue;
                        }

                        ModelRoute? donor = existing ?? (route.WeaponSet ? StockWardrobe.FindModel(byPath, route, slot, keepWeapon: false) : null);
                        if (donor == null)
                            continue;
                        file = Cached($"{Stamp(donor)}|{Stamp(route)}", Extension(route), () => Compose(route, Body(donor)));
                    }
                    else
                    {
                        string? model = costume.ModelFor(route.Slot, route.Awakened, route.Loose);
                        if (model == null)
                            continue;
                        ModelRoute basis = Basis(route);
                        file = Cached($"{FileStamp(model)}|{Stamp(basis)}", Extension(basis), () => Compose(basis, File.ReadAllBytes(model)));
                    }

                    string alias = route.Alias(costume.Id);
                    context.RelativePathToFileMap.Add(Path.Combine("R2", alias.Replace('/', Path.DirectorySeparatorChar)), new List<BindFile> { Bound(file) });
                    aliases.Add(costume.Id, RouteBytes(alias));
                    usable.Add(costume.Id);
                }
                catch (Exception exception) when (IsAssetError(exception))
                {
                    log($"Skipped {costume.Name} on {route.Path}. {exception.Message}");
                }
            }
            if (aliases.Count > 0)
                routes.Add(route.Path, new BoundRoute(route.Owner, aliases));
        }

        // Some native paths omit mdl2 even when the resolver selects a loose PC GMO there.
        foreach (var (path, binding) in routes.ToArray())
            if (path.StartsWith("mdl2/model/player/", StringComparison.OrdinalIgnoreCase))
                routes.TryAdd(path[5..], binding);

        RemoveUnused(used);
        var available = costumes.Where(costume => usable.Contains(costume.Id)).ToArray();
        foreach (Costume rejected in costumes.Where(costume => !usable.Contains(costume.Id)))
            log($"No usable game model was found for {rejected.Owner.Name}'s {rejected.Name}.");
        int stockCount = available.Count(costume => costume.StockSlot != null);
        log($"Granted {stockCount} stock outfits and {available.Length - stockCount} contributed costumes.");
        return new WardrobeInventory(available, routes);

        // Every costume slot of a Multiple Weapons set shares the set's motions, so slots build on the base pack and share files.
        ModelRoute Basis(ModelRoute route)
        {
            if (!route.WeaponSet || route.Slot.Length == 0)
                return route;
            string weapon = route.Stem[route.Stem.IndexOf("_wp", StringComparison.Ordinal)..];
            return byPath.GetValueOrDefault($"model/pack/{route.Owner.Model}{weapon}.pac") ?? route;
        }

        // Another mod's outfit for the same costume slot, which Multiple Weapons' own pack would otherwise hide.
        ModelRoute? InstalledOutfit(ModelRoute weapon)
        {
            string stem = weapon.Stem[..weapon.Stem.IndexOf("_wp", StringComparison.Ordinal)];
            foreach (string path in new[] { $"model/pack/{stem}.pac", $"mdl2/model/player/{stem}.gmo" })
            {
                if (!byPath.TryGetValue(path, out ModelRoute? outfit))
                    continue;
                string? mod = templates[outfit].ModId;
                bool replaced = mod != null && !Same(mod, templates[weapon].ModId) && !Same(mod, Mod.Id);
                if (replaced || (overlays.TryGetValue(path, out var files) && files.Any(file => Path.GetExtension(file.Name).Equals(".gmo", StringComparison.OrdinalIgnoreCase))))
                    return outfit;
            }
            return null;
        }

        byte[] Body(ModelRoute route) => Read(route).Body.Data;

        byte[] Compose(ModelRoute basis, byte[] mesh)
        {
            var (pack, index, body) = Read(basis);
            byte[] gmo = Gmo.Merge(mesh, body.Data, basis.WeaponSet);
            if (pack == null)
                return gmo;
            pack[index] = body with { Data = gmo };
            using var output = new MemoryStream();
            Pac.Write(output, pack);
            return output.ToArray();
        }

        (List<PackEntry>? Entries, int Index, PackEntry Body) Read(ModelRoute route)
        {
            if (last.Route != route)
                last = (route, templates[route].Read());
            byte[] bytes = last.Bytes;
            if (route.Loose)
                return (null, -1, new PackEntry("", bytes));

            var entries = Pac.Read(bytes);
            if (overlays.TryGetValue(route.Path, out var additions))
                ApplyOverlays(entries, additions);
            int index = Pac.MainModelIndex(entries, route.Owner.Model, route.Stem);
            return (entries, index, entries[index]);
        }

        string Stamp(ModelRoute route) => templates[route].Stamp +
            string.Concat(overlays.GetValueOrDefault(route.Path)?.Select(file => $"|{file.Name}={FileStamp(file.File)}") ?? Enumerable.Empty<string>());

        string Cached(string inputs, string extension, Func<byte[]> build)
        {
            byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes($"{CacheVersion}|{inputs}"));
            string path = Path.Combine(_cache, Convert.ToHexString(digest, 0, 12) + extension);
            if (used.Add(path) && !File.Exists(path))
            {
                try
                {
                    string temp = $"{path}.{Environment.ProcessId}.tmp";
                    File.WriteAllBytes(temp, build());
                    File.Move(temp, path, true);
                }
                catch
                {
                    used.Remove(path);
                    throw;
                }
            }
            return path;
        }
    }

    private static BindFile Bound(string file) => new() { FullPath = file, ModId = Mod.Id, LastWriteTime = File.GetLastWriteTime(file) };

    private static string Extension(ModelRoute route) => route.Loose ? ".gmo" : ".pac";

    private static byte[] RouteBytes(string alias) => Encoding.ASCII.GetBytes(alias + '\0');

    private static bool Same(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static string FileStamp(string path)
    {
        var info = new FileInfo(path);
        return $"{path}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
    }

    private static Dictionary<ModelRoute, Template> WithOverrides(
        ICriFsRedirectorApi.BindContext context, Dictionary<ModelRoute, Template> archives)
    {
        var sources = new Dictionary<ModelRoute, Template>(archives);
        foreach (var (key, files) in context.RelativePathToFileMap)
        {
            ModelRoute? route = ModelRoute.Parse(key);
            if (route == null || files.Count == 0)
                continue;
            string path = files[^1].FullPath;
            string? mod = files.FindLast(file => !MotionMods.Contains(file.ModId, StringComparer.OrdinalIgnoreCase)).ModId;
            sources[route] = new Template(FileStamp(path), key, mod, () => File.ReadAllBytes(path));
        }

        return sources;
    }

    private Dictionary<ModelRoute, Template> ReadArchives()
    {
        var sources = new Dictionary<ModelRoute, Template>();
        var library = cri.GetCriFsLib();
        foreach (string cpk in cri.GetCpkFilesInGameDir())
        {
            try
            {
                string stamp = FileStamp(cpk);
                foreach (var entry in cri.GetCpkFilesCached(cpk).Files)
                {
                    ModelRoute? route = ModelRoute.Parse(entry.FullPath);
                    if (route == null || sources.ContainsKey(route))
                        continue;
                    var file = entry.File;
                    sources.Add(route, new Template($"{stamp}:{entry.FullPath}", null, null, () =>
                    {
                        using var stream = File.Open(cpk, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var reader = library.CreateCpkReader(stream, false);
                        using var data = reader.ExtractFile(file);
                        return data.Span.ToArray();
                    }));
                }
            }
            catch (Exception exception) when (IsAssetError(exception))
            {
                log($"Could not read archives from {cpk}. {exception.Message}");
            }
        }

        return sources;
    }

    private Dictionary<string, List<(string Name, string File)>> FindOverlays()
    {
        var overlays = new Dictionary<string, List<(string, string)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in pak.GetEmulatorInput())
        {
            string route = input.Route.Replace('\\', '/').TrimEnd('/');
            int start = route.IndexOf("model/pack/", StringComparison.OrdinalIgnoreCase);
            if (start < 0)
                continue;
            route = route[start..];
            int end = route.IndexOf(".pac/", StringComparison.OrdinalIgnoreCase);
            string subdirectory = "";
            if (end >= 0)
            {
                subdirectory = route[(end + 5)..];
                route = route[..(end + 4)];
            }
            if (ModelRoute.Parse(route) == null)
                continue;

            if (!overlays.TryGetValue(route, out var files))
                overlays.Add(route, files = new List<(string, string)>());
            foreach (string file in input.Files.Files)
                files.Add((Path.Combine(subdirectory, file).Replace('\\', '/'), Path.Combine(input.Files.Directory.FullPath, file)));
        }
        return overlays;
    }

    private static void ApplyOverlays(List<PackEntry> pack, List<(string Name, string File)> overlays)
    {
        foreach (var (name, file) in overlays)
        {
            var entry = new PackEntry(name, File.ReadAllBytes(file));
            int index = pack.FindIndex(old => old.Name.Replace('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                pack[index] = entry with { Name = pack[index].Name };
            else
                pack.Add(entry);
        }
    }

    private void RemoveUnused(HashSet<string> used)
    {
        foreach (string file in Directory.EnumerateFiles(_cache))
        {
            if (used.Contains(file))
                continue;
            try { File.Delete(file); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    // Builds before 2026-12-11 went to a per-launch folder that nothing cleans up anymore.
    private void DeleteOldBuilds()
    {
        string old = Path.Combine(directory, "Packs");
        try
        {
            if (Directory.Exists(old))
                Directory.Delete(old, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log($"Could not remove the old pack folder. {exception.Message}");
        }
    }

    private static bool IsAssetError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OverflowException;
}
