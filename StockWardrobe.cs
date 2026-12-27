namespace CostumeFramework;

internal static class StockWardrobe
{
    private static readonly IReadOnlyDictionary<string, string> NoModels = new Dictionary<string, string>();

    internal static IEnumerable<Costume> Discover(IEnumerable<ModelRoute> archiveRoutes)
    {
        foreach (ModelRoute route in archiveRoutes)
        {
            if (route.Loose || route.WeaponSet || route.Awakened || route.Slot == "_nx")
                continue;

            Character character = route.Owner;
            ulong id = 0xF000_0000_0000_0000UL |
                ((ulong)Convert.ToUInt16(character.Model[2..], 16) << 16) |
                (route.Slot.Length == 0 ? 0UL : 1UL + uint.Parse(route.Slot[2..]));
            yield return new Costume(id, Name(character, route.Slot), "Persona 3 Portable", character, NoModels, route.Slot);
        }
    }

    internal static ModelRoute? FindModel(
        IReadOnlyDictionary<string, ModelRoute> available, ModelRoute current, string slot, bool keepWeapon)
    {
        string weapon = current.WeaponSet && keepWeapon ? current.Stem[current.Stem.IndexOf("_wp", StringComparison.Ordinal)..] : "";
        if (current.Awakened && weapon.EndsWith("a", StringComparison.Ordinal))
            weapon = weapon[..^1];

        string stem = current.Owner.Model + slot + weapon;
        int slash = current.Path.LastIndexOf('/');
        string prefix = current.Path[..(slash + 1)];
        string extension = current.Loose ? ".gmo" : ".pac";
        if (current.Awakened && available.TryGetValue(prefix + stem + "a" + extension, out ModelRoute? awakened))
            return awakened;
        return available.GetValueOrDefault(prefix + stem + extension);
    }

    private static string Name(Character character, string slot) => (character.Name, slot) switch
    {
        ("Aigis", "") => "Aigis Classic",
        ("Koromaru", "") => "Koromaru Classic",
        (_, "") => "SEES Uniform",
        ("Makoto", "_c0") => "Blue Swim Trunks",
        ("Kotone", "_c0") => "Pink Bikini",
        ("Yukari", "_c0") => "Trim Bikini",
        ("Mitsuru", "_c0") => "Elegant Bikini",
        ("Junpei", "_c0") => "Bermuda Shorts",
        ("Akihiko", "_c0") => "Speedy Briefs",
        ("Aigis", "_c0") => "Blue Dress",
        (_, "_c1") => "Summer Clothes",
        (_, "_c2") => "Winter Clothes",
        (_, "_c3") => "Maid Outfit",
        (_, "_c4" or "_c9") => "School Uniform",
        ("Kotone" or "Yukari" or "Mitsuru", "_c5") => "High-Cut Armor",
        (_, "_c5") => "Shirt of Chivalry",
        ("Yukari" or "Mitsuru" or "Aigis", "_c6") => "Christmas Outfit",
        (_, "_c6") => "Butler Outfit",
        _ => $"Costume {slot[2..]}"
    };
}

