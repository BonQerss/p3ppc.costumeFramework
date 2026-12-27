using System.Text.RegularExpressions;

namespace CostumeFramework;

internal sealed partial record ModelRoute(string Path, Character Owner, string Stem, string Slot, bool Awakened, bool WeaponSet, bool Loose)
{
    internal static ModelRoute? Parse(string path)
    {
        path = path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        if (path.StartsWith("r2/", StringComparison.Ordinal))
            path = path[3..];
        Match match = PackPattern().Match(path);
        bool loose = !match.Success;
        if (loose)
            match = LoosePattern().Match(path);
        if (!match.Success)
            return null;

        Character? owner = Character.Party.FirstOrDefault(character => character.Model == match.Groups["model"].Value);
        return owner == null ? null : new ModelRoute(path, owner, match.Groups["stem"].Value, match.Groups["slot"].Value,
            match.Groups["awake"].Success, match.Groups["weapon"].Success, loose);
    }

    internal string Alias(ulong id) => Path.Insert(Path.LastIndexOf('.'), $"_cf{id:x16}");

    [GeneratedRegex(@"^model/pack/(?<stem>(?<model>bc[0-9a-f]{3})(?<slot>_c\d+|_nx)?(?<weapon>_wp[0-9]+)?(?<awake>a)?)\.pac$", RegexOptions.CultureInvariant)]
    private static partial Regex PackPattern();

    [GeneratedRegex(@"^(?:mdl2/)?model/player/(?<stem>(?<model>bc[0-9a-f]{3})(?<slot>_c\d+|_nx)?)\.gmo$", RegexOptions.CultureInvariant)]
    private static partial Regex LoosePattern();
}


