using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Deathborn.Client.Rendering.Characters;

/// <summary>Resolves equipped Farm RPG layers for the current clip.</summary>
public sealed class SpriteAssembler
{
    private readonly SpriteLayer[] _buffer = new SpriteLayer[16];
    private int _layerCount;

    public ReadOnlySpan<SpriteLayer> Assemble(
        in CharacterAppearance appearance,
        in CharacterEquipment equipment,
        CharacterClip clip)
    {
        _layerCount = 0;

        TryAddFarmTexture(
            FarmRpgCharacterSprites.SkinLayerId(appearance.SkinTone),
            clip,
            CharacterLayerId.Body,
            appearance.SkinPalette);
        TryAddFarmTexture(
            FarmRpgCharacterSprites.EyesLayerId(appearance.EyeColor, appearance.GenderId),
            clip,
            CharacterLayerId.Eyes,
            appearance.EyePalette);
        TryAddEquipment(equipment.ChestId, clip);
        TryAddEquipment(appearance.HairStyleId, clip, appearance.HairPalette);
        if (clip is CharacterClip.FishWait or CharacterClip.FishReel)
            TryAddFarmTexture("weapon-fishing-rod", clip, CharacterLayerId.Weapon);
        else if (clip == CharacterClip.Hoe)
            TryAddFarmTexture("tool-hoe", clip, CharacterLayerId.Weapon);
        else if (clip == CharacterClip.Water)
            TryAddFarmTexture("tool-watering", clip, CharacterLayerId.Weapon);
        else if (clip == CharacterClip.Mine)
            TryAddFarmTexture("tool-pickaxe", clip, CharacterLayerId.Weapon);
        else if (clip == CharacterClip.Chop)
            TryAddFarmTexture("tool-axe", clip, CharacterLayerId.Weapon);
        else if (clip is CharacterClip.Plant or CharacterClip.HoldUp)
        {
            // Empty-handed farm gesture: no weapon or tool layer.
        }
        else
            TryAddEquipment(equipment.WeaponId, clip);

        if (clip == CharacterClip.Cast)
        {
            TryAddFarmTexture("weapon-staff", clip, CharacterLayerId.Weapon);
            TryAddFarmTexture("fx-cast", clip, CharacterLayerId.SpellEffect);
        }

        if (clip == CharacterClip.ShieldBash)
            TryAddFarmTexture("weapon-shield", clip, CharacterLayerId.Shield);

        return _buffer.AsSpan(0, _layerCount);
    }

    private void TryAddFarmTexture(
        string? layerId,
        CharacterClip clip,
        CharacterLayerId slot,
        CharacterPalette? palette = null)
    {
        var source = FarmRpgCharacterSprites.TryGetLayer(layerId, clip);
        if (source == null)
            return;
        _buffer[_layerCount++] = new SpriteLayer(
            palette is { } color ? CharacterPaletteTextureCache.Get(source, color) : source,
            slot);
    }

    private void TryAddEquipment(string? itemId, CharacterClip clip, CharacterPalette? palette = null)
    {
        if (string.IsNullOrEmpty(itemId))
            return;
        if (!CharacterLayerCatalog.TryGetItem(itemId, out _))
            return;

        var source = CharacterLayerCatalog.TryGetTexture(itemId, clip);
        if (source == null)
            return;

        _buffer[_layerCount++] = new SpriteLayer(
            palette is { } color ? CharacterPaletteTextureCache.Get(source, color) : source,
            CharacterLayerCatalog.GetLayerId(itemId));
    }
}
