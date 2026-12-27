# P3P Costume Framework

Enable the framework in Reloaded II. P3P's base-game outfits are available automatically, and enabled costume packs add to the same list. Open **Equip**, select a party member, and choose the **Clothes** row below **Accessory**. Choose **Default** to use the appearance associated with your equipped armor. Disable the old Outfit Selector when testing the framework's Equip menu.

The change applies when P3P next loads that character's model. Outfits are stored in the save file itself, in party data the game saves but never uses, so saving keeps the current outfits with that save and loading it brings them back. A new game or a save made without the framework starts in default clothes. Makoto and Kotone have separate selections.

## Add a costume pack

Add the framework's ID to your pack's Reloaded mod dependencies. A content-only pack can leave its mod DLL field empty.

```json
"ModDependencies": ["p3ppc.costumeFramework"]
```

Place the GMOs under `Costumes/<Character>` in the pack. You can also put the character folders directly in the mod root.

```text
ModConfig.json
Costumes/
  Yukari/
    Dancing Outfit.gmo
    Winter Uniform/
      bc002.gmo
      bc002_c0.gmo
      bc002_c1.gmo
      bc002_c1a.gmo
  Kotone/
    Stage Outfit.gmo
```

Each named GMO or named outfit folder becomes a wardrobe entry. Files with native model names directly in a character folder form one outfit named after the pack. A folder containing one GMO can use any descriptive filename for that GMO. Use the native filenames shown below when supplying several models in one outfit.

| Character folder | Base GMO |
| --- | --- |
| Makoto | `bc001.gmo` |
| Kotone (or FemC) | `bc063.gmo` |
| Yukari | `bc002.gmo` |
| Junpei | `bc005.gmo` |
| Akihiko | `bc007.gmo` |
| Mitsuru | `bc004.gmo` |
| Fuuka | `bc006.gmo` |
| Aigis | `bc003.gmo` |
| Ken | `bc008.gmo` |
| Shinjiro | `bc009.gmo` |
| Koromaru | `bc00A.gmo` |

A single base GMO works across the character's normal costume variants. Optional `_c0`, `_c1`, and other matching suffixes supply a different mesh when P3P requests that variant. An `a` at the end supplies an awakened variant. For an awakened pack, the framework checks the exact awakened variant, the general awakened GMO, the corresponding regular variant, then the base. With no base, the first regular variant supplies the fallback. `field.gmo` is optional for installations with a matching loose character GMO route. The PC stock archives use the character PACs.

## Descriptions

The Clothes list shows a description for the highlighted outfit, the same way the game describes equipment. Place a `description.msg` in an outfit folder, or beside the character folder's native-named GMOs. For a named GMO, use a `.msg` with the same name, such as `Dancing Outfit.msg`. Write it like a P3P message, or as plain text, which wraps automatically:

```text
[s]Phantom thief garb of[n]Joker from Persona 5.[n][e]
```

Two lines of about 28 characters fit. Outfits without a description show the pack's name.

## Outfit IDs

The framework assigns a stable ID from the pack's mod ID, character, and outfit name on disk. Keep those names stable across updates to preserve players' selections. Model files inside an existing outfit folder can be replaced without changing the outfit ID.

## Pack loading

The framework detects the standard outfit variants for each character in the game's CPK archives. The game chooses its normal, armor variant, awakened, or weapon pack as usual. The framework builds a separate PAC using the effective CPK or CRI replacement and the available PAK Emulator folder additions. It keeps the original internal filenames and accompanying entries such as voices and effects. A compatible GMO with its own motions keeps them in the standard packs. The framework adds missing source motions and applies the loaded weapon pack's motions and weapon attachments on Multiple Weapons routes. Outfit GMOs should use a skeleton compatible with the character they're filed under. The Reloaded log lists any variant that could not be built.

Built packs are kept in the framework's mod configuration folder under `Cache` and reused until an outfit, a game pack or a mod's replacement changes. The first start after a change takes longer.

## Multiple Weapons

The framework works with Multiple Weapons on its own, so **Multiple Weapons: Costume Support** is not needed; disable it. Every outfit in the Clothes list is built onto the weapon set chosen in Multiple Weapons' settings. Another mod's protagonist outfit, from a CRI replacement or a PAK Emulator folder, is also put onto Multiple Weapons' packs while **Default** is selected.

## Build

Run `dotnet build -c Release` with `RELOADEDIIMODS` set to a Reloaded II Mods directory containing the dependencies. You can also pass `-p:ReloadedMods=<path>`.
