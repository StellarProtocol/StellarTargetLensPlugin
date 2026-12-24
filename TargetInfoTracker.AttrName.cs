using System;

namespace Stellar.TargetLens;

/// <summary>
/// Target-HUD name fallback: the live entity's <c>AttrName</c> (see <see cref="EntityAttrName"/>), used only after the
/// CombatLookup / config-row / MonsterTable ladder in <c>Poll()</c> comes back empty — e.g. the S4 "Illusion-Shroud"
/// Denvel / Void Denvel boss variants, whose MonsterTable rows (1708 / 1709) have an empty Name.
/// </summary>
internal sealed partial class TargetInfoTracker
{
    // Poll() runs once per rendered frame, so the native read is cached for the current target uuid. A hit sticks
    // until the target changes; a miss ("") is retried at most once per AttrNameMissRetryMs in case the server sets
    // AttrName a moment after the entity streams in.
    private const long AttrNameMissRetryMs = 1000;
    private long   _attrNameUuid;
    private string _attrNameValue = "";
    private long   _attrNameReadMs;   // Environment.TickCount64 of the last native read for _attrNameUuid

    private string ResolveTargetAttrName(long uuid, object ent)
    {
        long now = Environment.TickCount64;
        if (uuid == _attrNameUuid && (_attrNameValue.Length > 0 || now - _attrNameReadMs < AttrNameMissRetryMs))
            return _attrNameValue;

        _attrNameUuid   = uuid;
        _attrNameValue  = EntityAttrName.Read(ent);
        _attrNameReadMs = now;
        return _attrNameValue;
    }
}
