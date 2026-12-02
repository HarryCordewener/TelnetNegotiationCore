using System.Collections.Generic;

namespace TelnetNegotiationCore.Protocols;

/// <summary>The editing and signal functions RFC 1184's SLC (Set Local Characters) can assign a character to.</summary>
public enum SlcFunction : byte
{
    Synch = 1,
    Break = 2,
    InterruptProcess = 3,
    AbortOutput = 4,
    AreYouThere = 5,
    EndOfRecord = 6,
    Abort = 7,
    EndOfFile = 8,
    Suspend = 9,
    EraseCharacter = 10,
    EraseLine = 11,
    EraseWord = 12,
    Reprint = 13,
    LiteralNext = 14,
    XOn = 15,
    XOff = 16,
    Forward1 = 17,
    Forward2 = 18,
}

/// <summary>The support level an SLC triplet carries in the low two bits of its flags.</summary>
public enum SlcLevel : byte
{
    /// <summary>The function is not supported.</summary>
    NoSupport = 0,

    /// <summary>The function is supported and its character cannot be changed.</summary>
    CantChange = 1,

    /// <summary>The function is supported and its character may be changed.</summary>
    Value = 2,

    /// <summary>Use the default character for the function.</summary>
    Default = 3,
}

/// <summary>One function's entry in an SLC table.</summary>
/// <param name="Level">How the function is supported.</param>
/// <param name="Value">The character assigned to it; meaningless at <see cref="SlcLevel.NoSupport"/>.</param>
/// <param name="Flags">The FLUSHIN (0x40) and FLUSHOUT (0x20) bits, if set.</param>
public readonly record struct SlcEntry(SlcLevel Level, byte Value, byte Flags = 0);

/// <summary>
/// RFC 1184 section 5's SLC exchange: one side's table of local characters, and what a peer's
/// triplets do to it.
/// </summary>
internal sealed class SlcTableState
{
    public const byte Ack = 0x80;
    public const byte FlushIn = 0x40;
    public const byte FlushOut = 0x20;
    private const byte LevelBits = 0x03;
    public const byte MaxFunction = (byte)SlcFunction.Forward2;

    private readonly SlcEntry[] _defaults = new SlcEntry[MaxFunction + 1];
    private readonly SlcEntry[] _current = new SlcEntry[MaxFunction + 1];

    public SlcTableState()
    {
        // BSD telnet's defaults: the usual Unix control characters.
        SetDefault(SlcFunction.InterruptProcess, 0x03, FlushIn | FlushOut);
        SetDefault(SlcFunction.AbortOutput, 0x0F, FlushOut);
        SetDefault(SlcFunction.AreYouThere, 0x14);
        SetDefault(SlcFunction.Abort, 0x1C, FlushIn | FlushOut);
        SetDefault(SlcFunction.EndOfFile, 0x04);
        SetDefault(SlcFunction.Suspend, 0x1A, FlushIn);
        SetDefault(SlcFunction.EraseCharacter, 0x7F);
        SetDefault(SlcFunction.EraseLine, 0x15);
        SetDefault(SlcFunction.EraseWord, 0x17);
        SetDefault(SlcFunction.Reprint, 0x12);
        SetDefault(SlcFunction.LiteralNext, 0x16);
        SetDefault(SlcFunction.XOn, 0x11);
        SetDefault(SlcFunction.XOff, 0x13);
        ResetToDefaults();
    }

    private void SetDefault(SlcFunction function, byte value, byte flags = 0) =>
        _defaults[(byte)function] = new SlcEntry(SlcLevel.Value, value, flags);

    /// <summary>Replaces one default, and the current entry with it.</summary>
    public void Configure(SlcFunction function, SlcEntry entry)
    {
        _defaults[(byte)function] = entry;
        _current[(byte)function] = entry;
    }

    public void ResetToDefaults() => _defaults.CopyTo(_current, 0);

    public IReadOnlyDictionary<SlcFunction, SlcEntry> Snapshot()
    {
        var snapshot = new Dictionary<SlcFunction, SlcEntry>();
        for (var f = 1; f <= MaxFunction; f++)
        {
            snapshot[(SlcFunction)f] = _current[f];
        }

        return snapshot;
    }

    /// <summary>Every supported function as triplets, for sending the whole table.</summary>
    public List<byte> AllTriplets()
    {
        var triplets = new List<byte>();
        for (var f = 1; f <= MaxFunction; f++)
        {
            var e = _current[f];
            triplets.Add((byte)f);
            triplets.Add((byte)((byte)e.Level | e.Flags));
            triplets.Add(e.Value);
        }

        return triplets;
    }

    /// <summary>
    /// Applies a peer's triplets and returns the triplets owed in reply (empty when none are).
    /// </summary>
    /// <param name="data">The SLC payload: function, flags, value, repeated.</param>
    /// <param name="isServer">
    /// Whether this side is the server, which settles crossed proposals by keeping its own value.
    /// </param>
    /// <param name="changed">Whether any entry of this side's table changed.</param>
    public List<byte> Process(IReadOnlyList<byte> data, bool isServer, out bool changed)
    {
        changed = false;
        var reply = new List<byte>();

        for (var i = 0; i + 2 < data.Count; i += 3)
        {
            var function = data[i];
            var flags = data[i + 1];
            var value = data[i + 2];
            var level = (SlcLevel)(flags & LevelBits);

            // Function 0 is about the whole table: DEFAULT resets it, VALUE asks for it.
            if (function == 0)
            {
                if (level == SlcLevel.Default)
                {
                    ResetToDefaults();
                    changed = true;
                }

                if (level is SlcLevel.Default or SlcLevel.Value)
                {
                    reply.AddRange(AllTriplets());
                }

                continue;
            }

            if (function > MaxFunction)
            {
                // A function this side has never heard of is not supported.
                if (level != SlcLevel.NoSupport) reply.AddRange([function, (byte)SlcLevel.NoSupport, 0]);
                continue;
            }

            var ours = _current[function];
            var flushBits = (byte)(flags & (FlushIn | FlushOut));

            if ((flags & Ack) != 0)
            {
                // An answer to something this side sent. Take it if it is what was proposed.
                if (ours.Level == level && ours.Value == value) continue;

                // Both sides proposed at once and each acknowledged the other's value. RFC 1184
                // section 5.5: the server ignores the acknowledgment and the client takes it, so both
                // end on the client's value.
                if (isServer && ours.Level == level) continue;

                if (level == SlcLevel.NoSupport || ours.Level != SlcLevel.CantChange)
                {
                    _current[function] = new SlcEntry(level, value, flushBits);
                    changed = true;
                }

                continue;
            }

            if (ours.Level == level && ours.Value == value && ours.Flags == flushBits)
            {
                continue;
            }

            switch (level)
            {
                case SlcLevel.Default:
                    _current[function] = _defaults[function];
                    changed = true;
                    Append(reply, function, _current[function], ack: false);
                    break;

                case SlcLevel.NoSupport:
                    _current[function] = new SlcEntry(SlcLevel.NoSupport, 0);
                    changed = true;
                    Append(reply, function, _current[function], ack: true);
                    break;

                default:
                    if (ours.Level == SlcLevel.CantChange && level == SlcLevel.CantChange)
                    {
                        // Two fixed values that differ cannot both hold, and repeating ours would loop:
                        // counter with the lower level, no support.
                        _current[function] = new SlcEntry(SlcLevel.NoSupport, 0);
                        changed = true;
                        Append(reply, function, _current[function], ack: false);
                        break;
                    }

                    if (ours.Level == SlcLevel.CantChange || _defaults[function].Level == SlcLevel.NoSupport)
                    {
                        // Refused: say what this side has instead.
                        Append(reply, function, ours, ack: false);
                        break;
                    }

                    _current[function] = new SlcEntry(level, value, flushBits);
                    changed = true;
                    Append(reply, function, _current[function], ack: true);
                    break;
            }
        }

        return reply;
    }

    private static void Append(List<byte> reply, byte function, SlcEntry entry, bool ack)
    {
        reply.Add(function);
        reply.Add((byte)((byte)entry.Level | entry.Flags | (ack ? Ack : 0)));
        reply.Add(entry.Value);
    }
}
