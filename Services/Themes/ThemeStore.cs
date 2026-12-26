using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using fuseraft.Web.Services.Audit;
using fuseraft.Web.Services.Users;

namespace fuseraft.Web.Services.Themes;

public sealed class ThemeException(string message) : Exception(message);

/// <summary>One colour a theme sets: a CSS variable of the stylesheet, its label, and what it colours.</summary>
public sealed record ThemeToken(string Name, string Label, string Hint);

/// <summary>A palette: a colour for each of <see cref="Themes.Tokens"/>, built on the light or the dark scheme.</summary>
public sealed class Theme
{
    public required string Id { get; init; }
    public required string Name { get; set; }
    /// <summary><c>light</c> or <c>dark</c>: the scheme it's built on, which sets form controls and scroll bars.</summary>
    public string Base { get; set; } = ColorSchemes.Light;
    public Dictionary<string, string> Colors { get; set; } = [];
    public string? OwnerId { get; set; }
    public string? Author { get; set; }
    /// <summary>Everyone on the server can use it; only its maker and admins change it.</summary>
    public bool Shared { get; set; }
    public DateTimeOffset Changed { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Changes whenever the colours do, so browsers fetch the new stylesheet.</summary>
    public string Stamp => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        Base + string.Concat(Colors.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Key + c.Value)))))[..12];
}

/// <summary>A pair of colours that need to differ enough to read, and how they compare.</summary>
public sealed record ContrastWarning(string Foreground, string Background, double Ratio, double Needed)
{
    public string Text => $"{Themes.LabelOf(Foreground)} on {Themes.LabelOf(Background)}: {Ratio:0.0}:1, below the {Needed:0.#}:1 that reads well.";
}

/// <summary>The theme vocabulary, the built-in palettes, colour checks, and the shareable file format.</summary>
public static partial class Themes
{
    /// <summary>The colours a theme sets, and only these: no raw CSS, so a theme can change how the server looks but nothing else.</summary>
    public static readonly IReadOnlyList<ThemeToken> Tokens =
    [
        new("bg",       "Background",        "The page"),
        new("surface",  "Surface",           "Cards, the sidebar and panels"),
        new("surface2", "Raised surface",    "Hovered rows, code, inputs"),
        new("border",   "Border",            "Card and table edges"),
        new("border2",  "Soft border",       "Dividers inside cards"),
        new("text",     "Text",              "Body text and headings"),
        new("muted",    "Muted text",        "Hints, labels and secondary text"),
        new("faint",    "Faint text",        "Placeholders and disabled items"),
        new("accent",   "Accent",            "Links, the selected page, primary highlights"),
        new("ok",       "Success",           "Passed, connected, done"),
        new("err",      "Error",             "Failures and destructive buttons"),
        new("warn",     "Warning",           "Things that need a look"),
        new("info",     "Information",       "Notes and running work"),
        new("purple",   "Highlight",         "Bots and secondary highlights"),
    ];

    public static readonly Dictionary<string, string> Light = new()
    {
        ["bg"] = "#ffffff", ["surface"] = "#fafafa", ["surface2"] = "#f2f2f2", ["border"] = "#e5e5e5", ["border2"] = "#efefef",
        ["text"] = "#0a0a0a", ["muted"] = "#6e6e6e", ["faint"] = "#a3a3a3", ["accent"] = "#c4452e", ["ok"] = "#1a7f37",
        ["err"] = "#cf222e", ["warn"] = "#9a6700", ["info"] = "#0969da", ["purple"] = "#8250df",
    };

    public static readonly Dictionary<string, string> Dark = new()
    {
        ["bg"] = "#0a0a0a", ["surface"] = "#111111", ["surface2"] = "#191919", ["border"] = "#262626", ["border2"] = "#1c1c1c",
        ["text"] = "#ededed", ["muted"] = "#8f8f8f", ["faint"] = "#5c5c5c", ["accent"] = "#e5764f", ["ok"] = "#3fb950",
        ["err"] = "#f85149", ["warn"] = "#d29922", ["info"] = "#58a6ff", ["purple"] = "#bc8cff",
    };

    public static Dictionary<string, string> Defaults(string scheme) => new(scheme == ColorSchemes.Dark ? Dark : Light);

    public static string LabelOf(string token) => Tokens.FirstOrDefault(t => t.Name == token)?.Label ?? token;

    [GeneratedRegex("^#[0-9a-f]{6}$")]
    private static partial Regex HexRegex();

    /// <summary><paramref name="value"/> as <c>#rrggbb</c> in lower case, from <c>#rgb</c> or <c>#rrggbb</c>; null if it's neither.</summary>
    public static string? NormalizeColor(string? value)
    {
        var v = value?.Trim().ToLowerInvariant();
        if (v is { Length: 4 } && v[0] == '#') v = $"#{v[1]}{v[1]}{v[2]}{v[2]}{v[3]}{v[3]}";
        return v is not null && HexRegex().IsMatch(v) ? v : null;
    }

    /// <summary>
    /// Every token, as a checked colour: missing ones come from <paramref name="scheme"/>'s defaults. Throws on a colour
    /// that isn't <c>#rrggbb</c> or a token that isn't one of <see cref="Tokens"/>, so nothing else reaches a stylesheet.
    /// </summary>
    public static Dictionary<string, string> Complete(IReadOnlyDictionary<string, string>? colors, string scheme)
    {
        var result = Defaults(scheme);
        foreach (var (token, value) in colors ?? new Dictionary<string, string>())
        {
            if (!result.ContainsKey(token)) throw new ThemeException($"\"{token}\" isn't a colour a theme can set.");
            result[token] = NormalizeColor(value) ?? throw new ThemeException($"{LabelOf(token)} is \"{value}\", not a colour like #1a2b3c.");
        }
        return result;
    }

    /// <summary>The stylesheet for a theme: its colours, over the built-in ones, for pages that name it.</summary>
    public static string Css(Theme theme)
    {
        var colors = Complete(theme.Colors, theme.Base);
        var sb = new StringBuilder();
        sb.Append($":root[data-theme][data-scheme] {{\n  color-scheme: {(theme.Base == ColorSchemes.Dark ? "dark" : "light")};\n");
        foreach (var t in Tokens) sb.Append($"  --{t.Name}: {colors[t.Name]};\n");
        sb.Append(theme.Base == ColorSchemes.Dark
            ? "  --backdrop: rgba(0,0,0,.6);\n  --shadow: 0 16px 48px rgba(0,0,0,.5);\n"
            : "  --backdrop: rgba(0,0,0,.3);\n  --shadow: 0 16px 48px rgba(0,0,0,.12);\n");
        sb.Append("}\n");
        return sb.ToString();
    }

    /// <summary>The theme-color the browser's own bar takes.</summary>
    public static string BarColor(Theme theme) => Complete(theme.Colors, theme.Base)["bg"];

    // WCAG 2 relative luminance and contrast ratio.
    private static double Luminance(string hex)
    {
        double Channel(int i)
        {
            var c = int.Parse(hex.AsSpan(1 + 2 * i, 2), NumberStyles.HexNumber) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(1) + 0.0722 * Channel(2);
    }

    public static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static readonly (string Fg, string Bg, double Needed)[] Pairs =
    [
        ("text", "bg", 4.5), ("text", "surface", 4.5), ("text", "surface2", 4.5),
        ("muted", "bg", 4.5), ("muted", "surface", 4.5),
        ("accent", "bg", 3), ("accent", "surface", 3),
        ("ok", "bg", 3), ("err", "bg", 3), ("warn", "bg", 3), ("info", "bg", 3), ("purple", "bg", 3),
    ];

    /// <summary>Pairs of colours that are hard to tell apart: 4.5:1 for text, 3:1 for accents and status colours (WCAG AA).</summary>
    public static IReadOnlyList<ContrastWarning> Check(IReadOnlyDictionary<string, string> colors, string scheme)
    {
        var c = Complete(colors, scheme);
        return [.. Pairs.Select(p => new ContrastWarning(p.Fg, p.Bg, Contrast(c[p.Fg], c[p.Bg]), p.Needed)).Where(w => w.Ratio < w.Needed)];
    }

    // ── The shareable file ──────────────────────────────────────────────────

    public const string FileFormat = "fuseraft-command-theme";

    private static readonly JsonSerializerOptions FileJson = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record ThemeFile(string Format, int Version, string Name, string Base, Dictionary<string, string> Colors, string? Author);

    /// <summary>A theme as a file to share: its name, scheme and colours, without who owns it on this server.</summary>
    public static string Export(Theme theme) =>
        JsonSerializer.Serialize(new ThemeFile(FileFormat, 1, theme.Name, theme.Base, Complete(theme.Colors, theme.Base), theme.Author), FileJson);

    /// <summary>Reads a shared theme file into a name, scheme and checked colours.</summary>
    public static (string Name, string Base, Dictionary<string, string> Colors) Read(string json)
    {
        ThemeFile? file;
        try { file = JsonSerializer.Deserialize<ThemeFile>(json, FileJson); }
        catch (JsonException) { throw new ThemeException("That isn't a theme file."); }
        if (file is null || file.Format != FileFormat) throw new ThemeException("That isn't a fuseraft Command theme file.");
        if (file.Version > 1) throw new ThemeException("That theme file is from a newer fuseraft Command.");
        var scheme = file.Base == ColorSchemes.Dark ? ColorSchemes.Dark : file.Base == ColorSchemes.Light ? ColorSchemes.Light
            : throw new ThemeException("A theme's base is light or dark.");
        return (CleanName(file.Name), scheme, Complete(file.Colors, scheme));
    }

    public static string CleanName(string? name)
    {
        var n = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        n = new string([.. n.Where(c => !char.IsControl(c))]);
        if (n.Length == 0) throw new ThemeException("Give the theme a name.");
        return n.Length > 40 ? n[..40] : n;
    }
}

/// <summary>
/// Themes made on this server, kept in <c>themes.json</c> in the data directory: each account's own, the ones shared with
/// everyone, and the default for accounts that haven't picked one.
/// </summary>
public sealed class ThemeStore
{
    /// <summary>What <see cref="WebUser.ThemeId"/> holds for the built-in look, as opposed to null, which follows the default.</summary>
    public const string BuiltIn = "none";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true,
    };

    private sealed class Data
    {
        public string? DefaultId { get; set; }
        public List<Theme> Themes { get; set; } = [];
    }

    private readonly string _path;
    private readonly ServerAudit _audit;
    private readonly Lock _lock = new();
    private Data _data;

    public event Action? Changed;

    public ThemeStore(IOptions<WebOptions> web, ServerAudit audit)
    {
        _path = Path.Combine(web.Value.ResolvedDataDirectory, "themes.json");
        _audit = audit;
        _data = Load();
    }

    private Data Load()
    {
        try { return File.Exists(_path) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(_path), Json) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    private void Persist()
    {
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_data, Json));
        File.Move(tmp, _path, overwrite: true);
    }

    public Theme? Find(string? id)
    {
        lock (_lock) return id is null ? null : _data.Themes.FirstOrDefault(t => t.Id == id);
    }

    public Theme? Default
    {
        get { lock (_lock) return _data.DefaultId is { } id ? _data.Themes.FirstOrDefault(t => t.Id == id && t.Shared) : null; }
    }

    /// <summary>The themes <paramref name="user"/> can use: their own and the shared ones.</summary>
    public IReadOnlyList<Theme> VisibleTo(WebUser user)
    {
        lock (_lock) return [.. _data.Themes.Where(t => t.Shared || t.OwnerId == user.Id).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public IReadOnlyList<Theme> SharedThemes()
    {
        lock (_lock) return [.. _data.Themes.Where(t => t.Shared).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The theme pages show for <paramref name="user"/> (or for someone not signed in): theirs, else the default; null for the built-in look.</summary>
    public Theme? For(WebUser? user)
    {
        if (user?.ThemeId == BuiltIn) return null;
        if (user?.ThemeId is { } id && Find(id) is { } t && (t.Shared || t.OwnerId == user.Id)) return t;
        return Default;
    }

    /// <summary>Whether <paramref name="user"/> may make themes: admins always, others when an admin allowed it.</summary>
    public static bool CanMake(WebUser user) => user.IsAdmin || user.CanMakeThemes;

    /// <summary>Whether <paramref name="user"/> may change or delete <paramref name="theme"/>: its maker, or an admin for a shared one.</summary>
    public static bool CanEdit(WebUser user, Theme theme) => CanMake(user) && (theme.OwnerId == user.Id || user.IsAdmin && theme.Shared);

    public Theme Create(WebUser by, string name, string scheme, IReadOnlyDictionary<string, string> colors, AuditActor actor)
    {
        if (!CanMake(by)) throw new ThemeException("Your account can't make themes; an admin can allow it on the Users page.");
        var theme = new Theme
        {
            Id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)),
            Name = Themes.CleanName(name),
            Base = scheme == ColorSchemes.Dark ? ColorSchemes.Dark : ColorSchemes.Light,
            OwnerId = by.Id,
            Author = by.Label,
        };
        theme.Colors = Themes.Complete(colors, theme.Base);
        lock (_lock)
        {
            if (_data.Themes.Count(t => t.OwnerId == by.Id) >= 50) throw new ThemeException("You have 50 themes; delete one first.");
            _data.Themes.Add(theme);
            Persist();
        }
        _audit.Record(AuditEvents.Settings, AuditEvents.ThemeSaved, actor, theme.Name, "new");
        Changed?.Invoke();
        return theme;
    }

    public void Save(WebUser by, string id, string name, string scheme, IReadOnlyDictionary<string, string> colors, AuditActor actor)
    {
        Theme theme;
        lock (_lock)
        {
            theme = _data.Themes.FirstOrDefault(t => t.Id == id) ?? throw new ThemeException("That theme is gone.");
            if (!ThemeStore.CanEdit(by, theme)) throw new ThemeException("Only the theme's maker, or an admin for a shared theme, can change it.");
            var scheme2 = scheme == ColorSchemes.Dark ? ColorSchemes.Dark : ColorSchemes.Light;
            var checkedColors = Themes.Complete(colors, scheme2);
            theme.Name = Themes.CleanName(name);
            theme.Base = scheme2;
            theme.Colors = checkedColors;
            theme.Changed = DateTimeOffset.UtcNow;
            Persist();
        }
        _audit.Record(AuditEvents.Settings, AuditEvents.ThemeSaved, actor, theme.Name);
        Changed?.Invoke();
    }

    public void SetShared(WebUser by, string id, bool shared, AuditActor actor)
    {
        Theme theme;
        lock (_lock)
        {
            theme = _data.Themes.FirstOrDefault(t => t.Id == id) ?? throw new ThemeException("That theme is gone.");
            if (!ThemeStore.CanEdit(by, theme)) throw new ThemeException("Only the theme's maker, or an admin, can share it or stop sharing it.");
            theme.Shared = shared;
            if (!shared && _data.DefaultId == id) _data.DefaultId = null;
            Persist();
        }
        _audit.Record(AuditEvents.Settings, shared ? AuditEvents.ThemeShared : AuditEvents.ThemeUnshared, actor, theme.Name);
        Changed?.Invoke();
    }

    public void Delete(WebUser by, string id, AuditActor actor)
    {
        Theme theme;
        lock (_lock)
        {
            theme = _data.Themes.FirstOrDefault(t => t.Id == id) ?? throw new ThemeException("That theme is gone.");
            if (!ThemeStore.CanEdit(by, theme)) throw new ThemeException("Only the theme's maker, or an admin for a shared theme, can delete it.");
            _data.Themes.Remove(theme);
            if (_data.DefaultId == id) _data.DefaultId = null;
            Persist();
        }
        _audit.Record(AuditEvents.Settings, AuditEvents.ThemeDeleted, actor, theme.Name);
        Changed?.Invoke();
    }

    /// <summary>Sets the theme accounts that haven't picked one see, and the sign-in pages; null for the built-in look. Admins only.</summary>
    public void SetDefault(WebUser by, string? id, AuditActor actor)
    {
        if (!by.IsAdmin) throw new ThemeException("Only admins set the default theme.");
        Theme? theme = null;
        lock (_lock)
        {
            if (id is not null)
            {
                theme = _data.Themes.FirstOrDefault(t => t.Id == id) ?? throw new ThemeException("That theme is gone.");
                if (!theme.Shared) throw new ThemeException("Share the theme before making it the default.");
            }
            _data.DefaultId = id;
            Persist();
        }
        _audit.Record(AuditEvents.Settings, AuditEvents.ThemeDefaultSet, actor, theme?.Name ?? "the built-in look");
        Changed?.Invoke();
    }

    /// <summary>For a configuration import: adds or replaces a shared theme by name, made by <paramref name="actor"/>. Returns its id.</summary>
    internal string ImportShared(string name, string scheme, IReadOnlyDictionary<string, string> colors, string? author, AuditActor actor)
    {
        Theme theme;
        lock (_lock)
        {
            theme = _data.Themes.FirstOrDefault(t => t.Shared && string.Equals(t.Name, name, StringComparison.CurrentCultureIgnoreCase))
                ?? new Theme { Id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)), Name = Themes.CleanName(name), Shared = true, OwnerId = actor.UserId };
            if (!_data.Themes.Contains(theme)) _data.Themes.Add(theme);
            theme.Base = scheme == ColorSchemes.Dark ? ColorSchemes.Dark : ColorSchemes.Light;
            theme.Colors = Themes.Complete(colors, theme.Base);
            theme.Author = author;
            theme.Changed = DateTimeOffset.UtcNow;
            Persist();
        }
        _audit.Record(AuditEvents.Settings, AuditEvents.ThemeSaved, actor, theme.Name, "imported");
        Changed?.Invoke();
        return theme.Id;
    }

    internal void ImportDefault(string? id, AuditActor actor)
    {
        lock (_lock) { _data.DefaultId = id; Persist(); }
        _audit.Record(AuditEvents.Settings, AuditEvents.ThemeDefaultSet, actor, id is null ? "the built-in look" : Find(id)?.Name);
        Changed?.Invoke();
    }
}
