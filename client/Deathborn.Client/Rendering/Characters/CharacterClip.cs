namespace Deathborn.Client.Rendering.Characters;

/// <summary>Shared animation clips — every layer sheet for a clip uses the same <see cref="AnimationSpecification"/>.</summary>
public enum CharacterClip
{
    Idle,
    Walk,
    Run,
    Attack,
    ShieldBash,
    Cast,
    Hurt,
    Death,
    Roll,
    FishWait,
    FishReel,
    /// <summary>Farm swing (Farm RPG "Pickaxe, Hoe" strip) with the hoe in hand.</summary>
    Hoe,
    /// <summary>Same body strip as <see cref="Hoe"/> but empty-handed (planting, feeding).</summary>
    Plant,
    Water,
    /// <summary>Hoe body swing with a pickaxe in hand (mining).</summary>
    Mine,
    /// <summary>Farm RPG "Axe and Sickle" swing with an axe in hand (woodcutting).</summary>
    Chop,
    /// <summary>Both arms raised overhead (Farm RPG "Carrying - Idle"), e.g. showing off a catch.</summary>
    HoldUp,
}
