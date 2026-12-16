using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Deathborn.Client.Rendering.Characters;

/// <summary>Loads Farm RPG modular layer sheets installed under Content/Characters/FarmRpg.</summary>
public static class FarmRpgCharacterSprites
{
    private static ContentManager? _content;
    private static readonly Dictionary<string, Texture2D?> Cache = new(StringComparer.Ordinal);

    public static void Load(ContentManager content) => _content = content;

    public static void ClearCache()
    {
        CharacterPaletteTextureCache.Clear();
        Cache.Clear();
    }

    public static Texture2D? TryGetLayer(string? layerId, CharacterClip clip)
    {
        if (_content == null || string.IsNullOrEmpty(layerId))
            return null;

        var key = $"{layerId}:{clip}";
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        var path = $"Characters/FarmRpg/layers/{layerId}/{ClipFileName(clip)}";
        try
        {
            var texture = _content.Load<Texture2D>(path);
            Cache[key] = texture;
            return texture;
        }
        catch (ContentLoadException)
        {
            if (clip is CharacterClip.FishWait or CharacterClip.FishReel)
            {
                var idle = TryGetLayer(layerId, CharacterClip.Idle);
                Cache[key] = idle;
                return idle;
            }
            Cache[key] = null;
            return null;
        }
    }

    public static string SkinLayerId(SkinTone tone) => tone switch
    {
        SkinTone.Fair => "skin-1",
        SkinTone.Tan => "skin-2",
        SkinTone.Olive => "skin-3",
        SkinTone.Dark => "skin-4",
        _ => "skin-1",
    };

    public static string EyesLayerId(EyeColor color, string? gender = null)
    {
        var prefix = string.Equals(gender, "female", StringComparison.OrdinalIgnoreCase)
            ? "eyes-female"
            : "eyes-male";
        return color switch
        {
            EyeColor.Blue => $"{prefix}-blue",
            EyeColor.Green => $"{prefix}-green",
            EyeColor.Gray or EyeColor.Hazel => $"{prefix}-black",
            _ => $"{prefix}-brown",
        };
    }

    private static string ClipFileName(CharacterClip clip) => clip switch
    {
        CharacterClip.Idle => "idle",
        CharacterClip.Cast => "cast",
        CharacterClip.Walk => "walk",
        CharacterClip.Run or CharacterClip.Roll => "run",
        CharacterClip.Attack => "attack",
        CharacterClip.ShieldBash => "shield_bash",
        CharacterClip.Hurt => "hurt",
        CharacterClip.Death => "death",
        CharacterClip.FishWait => "fish_wait",
        CharacterClip.FishReel => "fish_reel",
        CharacterClip.Hoe or CharacterClip.Plant or CharacterClip.Mine => "hoe",
        CharacterClip.Water => "water",
        CharacterClip.Chop => "chop",
        CharacterClip.HoldUp => "hold_up",
        _ => "idle",
    };
}
