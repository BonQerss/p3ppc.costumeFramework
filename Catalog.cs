using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CostumeFramework;

internal sealed record Character(string Name, string Model, params string[] Aliases)
{
    internal static readonly Character[] Party =
    {
        new("Makoto", "bc001", "MaleProtag"),
        new("Kotone", "bc063", "FemC", "FemaleProtag"),
        new("Yukari", "bc002"),
        new("Junpei", "bc005"),
        new("Akihiko", "bc007"),
        new("Mitsuru", "bc004"),
        new("Fuuka", "bc006"),
        new("Aigis", "bc003", "Aegis"),
        new("Ken", "bc008"),
        new("Shinjiro", "bc009", "Sinjiro"),
        new("Koromaru", "bc00a")
    };

    internal bool Matches(string name) => Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
        Aliases.Contains(name, StringComparer.OrdinalIgnoreCase);

    // Kotone is the protagonist, member 1
    internal int Member => Model == "bc063" ? 1 : Convert.ToInt32(Model[2..], 16);
}

internal sealed record Costume(ulong Id, string Name, string ModName, Character Owner, IReadOnlyDictionary<string, string> Models,
    string? StockSlot = null, string? Description = null)
{
    internal string? ModelFor(string slot, bool awakened, bool loose)
    {
        string? Find(string key) => Models.GetValueOrDefault(key);
        string? model = loose ? Find("field" + slot) ?? Find("field") : null;
        if (model != null)
            return model;

        model = awakened ? Find(slot + "a") ?? Find("a") : null;
        return model ?? Find(slot) ?? Find("") ??
            Models.Where(pair => !pair.Key.StartsWith("field", StringComparison.Ordinal))
                .OrderBy(pair => pair.Key.EndsWith("a", StringComparison.Ordinal))
                .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .FirstOrDefault().Value;
    }
}

internal sealed record Provider(string Id, string Name, string Directory);

internal static partial class Catalog
{
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

    internal static Costume[] Discover(IEnumerable<Provider> providers, Action<string> log)
    {
        var catalog = new Dictionary<ulong, Costume>();
        foreach (Provider provider in providers.OrderBy(mod => mod.Id, IgnoreCase))
        {
            var manifest = new HashSet<string>(IgnoreCase);
            foreach (string root in new[] { Path.Combine(provider.Directory, "Costumes"), provider.Directory })
            {
                if (!Directory.Exists(root))
                    continue;

                foreach (var directory in Directory.EnumerateDirectories(root).OrderBy(path => path, IgnoreCase))
                {
                    Character? character = Character.Party.FirstOrDefault(member => member.Matches(Path.GetFileName(directory)));
                    if (character == null)
                        continue;

                    var flat = ModelsIn(directory).ToArray();
                    var variants = flat.Where(file => Slot(character, file) != null).ToArray();
                    if (variants.Length > 0)
                        Add(provider.Name, "@root", variants, Path.Combine(directory, "description.msg"));
                    foreach (string file in flat.Except(variants))
                        Add(Path.GetFileNameWithoutExtension(file), "file/" + Path.GetFileNameWithoutExtension(file), new[] { file },
                            Path.ChangeExtension(file, ".msg"));
                    foreach (string outfit in Directory.EnumerateDirectories(directory).OrderBy(path => path, IgnoreCase))
                        Add(Path.GetFileName(outfit), "folder/" + Path.GetFileName(outfit), ModelsIn(outfit).ToArray(),
                            Path.Combine(outfit, "description.msg"));

                    void Add(string name, string key, string[] files, string description)
                    {
                        if (files.Length == 0)
                            return;
                        var models = new Dictionary<string, string>(IgnoreCase);
                        foreach (string file in files)
                        {
                            string? slot = Slot(character, file);
                            if (slot == null && files.Length == 1 &&
                                !Path.GetFileName(file).StartsWith("bc", StringComparison.OrdinalIgnoreCase))
                                slot = "";
                            if (slot == null)
                            {
                                log($"Skipped {file}. The filename does not identify a model variant for {character.Name}.");
                                continue;
                            }
                            if (!models.TryAdd(slot, file))
                            {
                                log($"Skipped duplicate variant {file} for {character.Name}.");
                            }
                        }

                        if (models.Count == 0)
                            return;
                        string identity = $"{provider.Id}/{character.Model}/{key}";
                        if (!manifest.Add(identity))
                        {
                            log($"Skipped duplicate outfit {identity}.");
                            return;
                        }
                        ulong id = BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToLowerInvariant())));
                        if (!catalog.TryAdd(id, new Costume(id, name, provider.Name, character, models, null, Descriptions.Read(description))))
                            log($"Costume ID collision for {identity}. Rename this outfit folder to assign a new ID.");
                    }
                }
            }
        }
        return catalog.Values.OrderBy(value => value.Name, IgnoreCase).ThenBy(value => value.ModName, IgnoreCase).ThenBy(value => value.Id).ToArray();
    }

    private static IEnumerable<string> ModelsIn(string directory) => Directory.EnumerateFiles(directory)
        .Where(file => Path.GetExtension(file).Equals(".gmo", StringComparison.OrdinalIgnoreCase))
        .OrderBy(file => file, IgnoreCase);

    private static string? Slot(Character character, string path)
    {
        string name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        if (name.StartsWith(character.Model, StringComparison.Ordinal))
            name = name[character.Model.Length..];
        else if (ModelPrefix().IsMatch(name))
            return null;
        if (name == "battle")
            return "";
        return SlotSuffix().IsMatch(name) ? name : null;
    }

    [GeneratedRegex(@"^bc[0-9a-f]{3}", RegexOptions.CultureInvariant)]
    private static partial Regex ModelPrefix();

    [GeneratedRegex(@"^(?:field(?:_c\d+)?|(?:_c\d+|_nx)?a?)$", RegexOptions.CultureInvariant)]
    private static partial Regex SlotSuffix();
}



