// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Core.Project;

/// <summary>Cartridge memory map.</summary>
public enum MapMode
{
    /// <summary>Mode 20.</summary>
    LoRom,
    /// <summary>Mode 21.</summary>
    HiRom,
    /// <summary>Mode 25, more than 32 Mbit.</summary>
    ExHiRom,
    /// <summary>Mode 23, SA-1 coprocessor.</summary>
    Sa1,
}

/// <summary>
/// Destination code stored at $FFD9. The 4th character of the game code is the
/// matching letter (see <see cref="DestinationInfo"/>).
/// </summary>
public enum Destination : byte
{
    Japan = 0x00,
    NorthAmerica = 0x01,
    Europe = 0x02,
    Scandinavia = 0x03,
    French = 0x06,
    Dutch = 0x07,
    Spanish = 0x08,
    German = 0x09,
    Italian = 0x0A,
    Chinese = 0x0B,
    Korean = 0x0D,
    Common = 0x0E,
    Canada = 0x0F,
    Brazil = 0x10,
    Australia = 0x11,
}

public static class DestinationInfo
{
    /// <summary>Letter used as the 4th character of the game code.</summary>
    public static char Letter(Destination destination) => destination switch
    {
        Destination.Japan => 'J',
        Destination.NorthAmerica => 'E',
        Destination.Europe => 'P',
        Destination.Scandinavia => 'W',
        Destination.French => 'F',
        Destination.Dutch => 'H',
        Destination.Spanish => 'S',
        Destination.German => 'D',
        Destination.Italian => 'I',
        Destination.Chinese => 'C',
        Destination.Korean => 'K',
        Destination.Common => 'A',
        Destination.Canada => 'N',
        Destination.Brazil => 'B',
        Destination.Australia => 'U',
        _ => throw new ArgumentOutOfRangeException(nameof(destination), destination, null),
    };

    /// <summary>True for destinations whose consoles run at 50 Hz (PAL).</summary>
    public static bool IsPal(Destination destination) => destination switch
    {
        Destination.Europe or Destination.Scandinavia or Destination.French or Destination.Dutch
            or Destination.Spanish or Destination.German or Destination.Italian
            or Destination.Australia or Destination.Chinese => true,
        _ => false,
    };
}

/// <summary>ROM registration data entered by the user.</summary>
public sealed class HeaderSettings
{
    /// <summary>Game title, up to 21 characters.</summary>
    public string Title { get; set; } = "NEW RETROFORGE GAME";

    /// <summary>2-character maker code. Neutral default for homebrew.</summary>
    public string MakerCode { get; set; } = "00";

    /// <summary>4-character game code; the last character usually matches the destination.</summary>
    public string GameCode { get; set; } = "RFGE";

    public Destination Destination { get; set; } = Destination.NorthAmerica;

    /// <summary>ROM version, starting at 0.</summary>
    public byte Version { get; set; }
}

/// <summary>Cartridge configuration.</summary>
public sealed class CartridgeSettings
{
    public MapMode MapMode { get; set; } = MapMode.LoRom;

    /// <summary>3.58 MHz access to banks $80+ (requires 120 ns ROM).</summary>
    public bool FastRom { get; set; } = true;

    /// <summary>ROM size in KiB (chip size of the cartridge).</summary>
    public int RomSizeKb { get; set; } = 256;

    /// <summary>Battery/work RAM size in KiB, 0 for none.</summary>
    public int SramSizeKb { get; set; }

    /// <summary>SRAM is battery backed (save games).</summary>
    public bool Battery { get; set; }
}

/// <summary>Root of a RetroForge project (.rfproj file).</summary>
public sealed class RfProject
{
    /// <summary>
    /// 1: header and cartridge settings (Phase 0).
    /// 2: start position and player charset (Phase 1); maps and tilesets live in data/.
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string Name { get; set; } = "New Game";

    public HeaderSettings Header { get; set; } = new();

    public CartridgeSettings Cartridge { get; set; } = new();

    /// <summary>Where the game starts (schema 2).</summary>
    public StartSettings Start { get; set; } = new();

    /// <summary>Player character graphics (schema 2).</summary>
    public PlayerSettings Player { get; set; } = new();

    /// <summary>Message font, window skin and text speed (Phase 2).</summary>
    public TextSettings Text { get; set; } = new();

    /// <summary>The title screen the game starts with.</summary>
    public TitleScreenSettings TitleScreen { get; set; } = new();

    /// <summary>The main menu's commands and the number of save files.</summary>
    public MenuSettings Menu { get; set; } = new();

    /// <summary>The player's HUD on the map.</summary>
    public HudSettings Hud { get; set; } = new();

    public BattleSettings Battle { get; set; } = new();
}

/// <summary>Facing direction; the order matches the rows of a charset image.</summary>
public enum Facing
{
    Down,
    Left,
    Right,
    Up,
}

public sealed class StartSettings
{
    /// <summary>Name of the start map (file data/maps/&lt;name&gt;.json).</summary>
    public string? Map { get; set; }

    public int X { get; set; }

    public int Y { get; set; }

    public Facing Facing { get; set; } = Facing.Down;
}

/// <summary>The look and sound of battles.</summary>
public sealed class BattleSettings
{
    /// <summary>Background picture relative to the project folder (256×224, at most 4 palettes), or null for black.</summary>
    public string? Background { get; set; }

    /// <summary>Song key of the battle music, or null to keep the map's song.</summary>
    public string? Music { get; set; }

    /// <summary>Song key played after a victory (while the rewards are shown), or null to keep the battle music.</summary>
    public string? VictoryMusic { get; set; }
}

public sealed class TitleScreenSettings{
    /// <summary>Picture relative to the project folder (256×224, 4bpp tiles), or null for black.</summary>
    public string? Picture { get; set; }

    /// <summary>Song key, or null for silence.</summary>
    public string? Music { get; set; }

    /// <summary>Start a new game on the map at once (for testing the game).</summary>
    public bool Skip { get; set; }

    /// <summary>Where the New game / Continue window is.</summary>
    public WindowPosition CommandPosition { get; set; } = WindowPosition.Bottom;
}

public sealed class PlayerSettings
{
    /// <summary>Charset image relative to the project folder (48×128, see CharsetConverter).</summary>
    public string? Charset { get; set; }

    /// <summary>The player's speed at the start of a new game.</summary>
    public MoveSpeed Speed { get; set; } = MoveSpeed.Normal;
}

/// <summary>A command of the main menu.</summary>
public enum MainMenuCommand
{
    Items,
    Equipment,
    Status,
    Save,
    Quit,
    Skills,
}

/// <summary>The main menu and the save files.</summary>
public sealed class MenuSettings
{
    public const int MinSaveFiles = 1, MaxSaveFiles = 8, DefaultSaveFiles = 3;

    /// <summary>The main menu's commands in their order (at least one, each at most once).</summary>
    public List<MainMenuCommand> Commands { get; set; } =
        [MainMenuCommand.Items, MainMenuCommand.Skills, MainMenuCommand.Equipment, MainMenuCommand.Status, MainMenuCommand.Save, MainMenuCommand.Quit];

    /// <summary>Save files (1-8); each is kept twice in SRAM.</summary>
    public int SaveFiles { get; set; } = DefaultSaveFiles;
}

/// <summary>Where the HUD stands on the map screen.</summary>
public enum HudCorner
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

/// <summary>
/// The HUD on the map: a window with the gold and the party leader's HP and MP, and the map's
/// name for a moment after entering it. Both stay hidden while a message is open.
/// </summary>
public sealed class HudSettings
{
    /// <summary>Frames the map's name is shown after entering a map.</summary>
    public const int NameFrames = 150;

    public bool Gold { get; set; }

    /// <summary>The party leader's HP and Max HP.</summary>
    public bool Hp { get; set; }

    /// <summary>The party leader's MP and Max MP.</summary>
    public bool Mp { get; set; }

    /// <summary>The map's name in a window at the top on entering a map (maps without a name show none).</summary>
    public bool MapName { get; set; }

    public HudCorner Corner { get; set; } = HudCorner.TopLeft;

    /// <summary>The window skin's frame around the HUD; without it the HUD is a plain panel.</summary>
    public bool Frame { get; set; } = true;

    /// <summary>The HUD is hidden at the start of a new game (until <see cref="ShowHud"/> shows it).</summary>
    public bool Hidden { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasLines => Gold || Hp || Mp;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOn => HasLines || MapName;
}

public sealed class TextSettings
{
    /// <summary>Font image relative to the project folder (128×144, see CompiledFont).</summary>
    public string Font { get; set; } = "assets/fonts/font.png";

    /// <summary>Window skin relative to the project folder (32×24, see WindowSkin).</summary>
    public string Window { get; set; } = "assets/system/window.png";

    /// <summary>Frames per character while a message is typed; 0 = fastest (4 characters per frame).</summary>
    public int Speed { get; set; } = 1;
}