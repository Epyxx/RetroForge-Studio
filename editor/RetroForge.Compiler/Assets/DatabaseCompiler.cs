// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using RetroForge.Compiler.Text;
using RetroForge.Core.Project;

namespace RetroForge.Compiler.Assets;

/// <summary>Layout of the database tables in ROM (engine/include/assets.inc).</summary>
public static class DatabaseLayout
{
    public const int ActorSize = 32;            // the level tables are in AssetLevelTables
    public const int ActorNameStrip = 0;        // word: menu strip of the name
    public const int ActorInitialLevel = 3;     // byte
    public const int ActorMaxLevel = 4;         // byte
    public const int ActorEquipment = 5;        // 5 bytes: weapon, shield, helmet, armor, accessory
    public const int ActorCharset = 10;         // word: index in AssetCharsetTable, $FFFF = none
    public const int ActorName = 16;            // 16 bytes, $00-padded

    /// <summary>One entry per level from level 1: total EXP (3 bytes + 0), then the six parameters as words.</summary>
    public const int LevelSize = 16;
    public const int LevelExp = 0;
    public const int LevelParameters = 4;

    public const int ItemSize = 32;
    public const int ItemKind = 0;              // byte, Core.Project.ItemKind
    public const int ItemFlags = 1;             // byte: bit 0 whole party, bit 1 reusable
    public const int ItemPrice = 2;             // 3 bytes + 0
    public const int ItemHp = 6;                // word
    public const int ItemMp = 8;                // word
    public const int ItemHpPercent = 10;        // byte
    public const int ItemMpPercent = 11;        // byte
    public const int ItemSwitch = 12;           // word
    public const int ItemBonuses = 14;          // 4 signed words: attack, defense, mind, agility
    public const int ItemEquippable = 22;       // dword: bit n = actor n + 1 can equip it
    public const int ItemAnimation = 26;        // byte: battle animation of a medicine or weapon, 0 = none

    public const byte FlagAll = 1;
    public const byte FlagReusable = 2;
}

/// <summary>The database as the engine reads it.</summary>
public sealed class CompiledDatabase
{
    public required byte[] Actors { get; init; }
    public required byte[] Items { get; init; }
    /// <summary>Level table of each actor (index = actor id − 1).</summary>
    public required IReadOnlyList<byte[]> Levels { get; init; }
    public required IReadOnlyList<int> StartParty { get; init; }
    public required int StartGold { get; init; }

    /// <summary>Battle animations in the database (AssetAnimations has an entry for each).</summary>
    public int AnimationCount { get; init; }

    public int ActorCount => Actors.Length / DatabaseLayout.ActorSize;

    /// <summary>Writes each actor's charset number (index in the charset table, $FFFF = none).</summary>
    public void SetCharsets(DatabaseData db, IReadOnlyList<string> charsets)
    {
        for (var i = 0; i < db.Actors.Count; i++)
        {
            var index = db.Actors[i].Charset is { } path ? charsets.ToList().IndexOf(path) : -1;
            var value = index < 0 ? 0xFFFF : index;
            Actors[i * DatabaseLayout.ActorSize + DatabaseLayout.ActorCharset] = (byte)value;
            Actors[i * DatabaseLayout.ActorSize + DatabaseLayout.ActorCharset + 1] = (byte)(value >> 8);
        }
    }
    public int ItemCount => Items.Length / DatabaseLayout.ItemSize;

    /// <summary>Blobs "db_actors", "db_items" and "db_levels{n}" (only those with data).</summary>
    public IEnumerable<AssetBlob> Blobs()
    {
        if (Actors.Length > 0)
        {
            yield return new AssetBlob("db_actors", Actors);
        }
        if (Items.Length > 0)
        {
            yield return new AssetBlob("db_items", Items);
        }
        for (var i = 0; i < Levels.Count; i++)
        {
            yield return new AssetBlob(LevelBlob(i), Levels[i]);
        }
    }

    public static string LevelBlob(int index) => FormattableString.Invariant($"db_levels{index}");
}

/// <summary>
/// Turns the database into ROM tables: actor records, item records and per actor a table of
/// total EXP and parameters for every level up to its maximum. Actor names must be drawable
/// with the message font, because messages and menus show them.
/// </summary>
public static class DatabaseCompiler
{
    public static CompiledDatabase? Compile(ProjectFolder folder, CompiledFont font, ICollection<string> errors,
        Menus.CompiledMenu? menu = null)
    {
        var db = folder.Database;
        var errorCount = errors.Count;
        var actors = new byte[db.Actors.Count * DatabaseLayout.ActorSize];
        var levels = new List<byte[]>();
        for (var i = 0; i < db.Actors.Count; i++)
        {
            var actor = db.Actors[i];
            foreach (var c in actor.Name.Where(c => c is < ' ' or > (char)0xFF || !font.Has((byte)c)).Distinct())
            {
                errors.Add(FormattableString.Invariant($"Database, actor {i + 1} ({actor.Name}): the font has no glyph for '{c}'."));
            }
            var record = i * DatabaseLayout.ActorSize;
            Put16(actors, record + DatabaseLayout.ActorNameStrip, menu?.ActorNameStrips[i] ?? Menus.CompiledMenu.NoStrip);
            var maxLevel = Math.Clamp(actor.MaxLevel, 1, Actor.LevelLimit);
            actors[record + DatabaseLayout.ActorInitialLevel] = (byte)Math.Clamp(actor.InitialLevel, 1, maxLevel);
            actors[record + DatabaseLayout.ActorMaxLevel] = (byte)maxLevel;
            foreach (var slot in Enum.GetValues<EquipSlot>())
            {
                actors[record + DatabaseLayout.ActorEquipment + (int)slot] = (byte)actor.Equipment[slot];
            }
            var name = Encoding.Latin1.GetBytes(actor.Name);
            Array.Copy(name, 0, actors, record + DatabaseLayout.ActorName, Math.Min(name.Length, DatabaseValidator.MaxNameLength));
            levels.Add(LevelTable(actor));
        }

        var items = new byte[db.Items.Count * DatabaseLayout.ItemSize];
        for (var i = 0; i < db.Items.Count; i++)
        {
            var item = db.Items[i];
            var record = i * DatabaseLayout.ItemSize;
            items[record + DatabaseLayout.ItemKind] = (byte)item.Kind;
            items[record + DatabaseLayout.ItemFlags] = (byte)((item.Target == ItemTarget.All ? DatabaseLayout.FlagAll : 0) |
                                                              (item.Reusable ? DatabaseLayout.FlagReusable : 0));
            Put24(items, record + DatabaseLayout.ItemPrice, item.Price);
            Put16(items, record + DatabaseLayout.ItemHp, item.Hp);
            Put16(items, record + DatabaseLayout.ItemMp, item.Mp);
            items[record + DatabaseLayout.ItemHpPercent] = (byte)item.HpPercent;
            items[record + DatabaseLayout.ItemMpPercent] = (byte)item.MpPercent;
            Put16(items, record + DatabaseLayout.ItemSwitch, item.Switch);
            Put16(items, record + DatabaseLayout.ItemBonuses + 0, item.Attack);
            Put16(items, record + DatabaseLayout.ItemBonuses + 2, item.Defense);
            Put16(items, record + DatabaseLayout.ItemBonuses + 4, item.Mind);
            Put16(items, record + DatabaseLayout.ItemBonuses + 6, item.Agility);
            var mask = 0u;
            foreach (var actorId in item.EquippableBy ?? [])
            {
                if (actorId is >= 1 and <= DatabaseData.MaxActors)
                {
                    mask |= 1u << (actorId - 1);
                }
            }
            Put16(items, record + DatabaseLayout.ItemEquippable, (int)(mask & 0xFFFF));
            Put16(items, record + DatabaseLayout.ItemEquippable + 2, (int)(mask >> 16));
            items[record + DatabaseLayout.ItemAnimation] = (byte)(db.Animation(item.Animation) is null ? 0 : item.Animation);
        }

        if (errors.Count > errorCount)
        {
            return null;
        }
        return new CompiledDatabase
        {
            Actors = actors,
            Items = items,
            Levels = levels,
            StartParty = [.. db.StartParty],
            StartGold = db.StartGold,
            AnimationCount = db.Animations.Count,
        };
    }

    /// <summary>Total EXP and the six parameters for levels 1 to the actor's maximum level.</summary>
    public static byte[] LevelTable(Actor actor)
    {
        var maxLevel = Math.Clamp(actor.MaxLevel, 1, Actor.LevelLimit);
        var table = new byte[maxLevel * DatabaseLayout.LevelSize];
        for (var level = 1; level <= maxLevel; level++)
        {
            var entry = (level - 1) * DatabaseLayout.LevelSize;
            Put24(table, entry + DatabaseLayout.LevelExp, actor.Exp.TotalFor(level));
            foreach (var parameter in Enum.GetValues<Parameter>())
            {
                Put16(table, entry + DatabaseLayout.LevelParameters + 2 * (int)parameter, actor.ParameterAt(parameter, level));
            }
        }
        return table;
    }

    private static void Put16(byte[] data, int offset, int value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
    }

    private static void Put24(byte[] data, int offset, int value)
    {
        Put16(data, offset, value);
        data[offset + 2] = (byte)(value >> 16);
    }
}
