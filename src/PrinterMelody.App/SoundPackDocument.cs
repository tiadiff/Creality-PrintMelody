using PrinterMelody.Core;

namespace PrinterMelody.App;

/// <summary>
/// The three slots being edited, the active slot and what was last saved, which decides the * marks.
/// Knows nothing about the window, so its rules are tested on their own.
/// </summary>
internal sealed class SoundPackDocument
{
    public const int SlotCount = 3;
    private readonly Melody[] _slots;
    private Melody[] _saved;

    public SoundPackDocument(IEnumerable<Melody> slots)
    {
        _slots = slots.Select(s => s.Copy()).ToArray();
        if (_slots.Length != SlotCount) throw new ArgumentException("A sound pack has three slots.", nameof(slots));
        _saved = Copies(_slots);
    }

    public int Active { get; private set; }

    public Melody this[int slot] => _slots[slot];

    public IReadOnlyList<Melody> Slots => _slots;

    public Melody Current => _slots[Active];

    public bool AllEmpty => _slots.All(s => s.Notes.Count == 0);

    public bool AnyDirty => Enumerable.Range(0, SlotCount).Any(IsDirty);

    public void Select(int slot)
    {
        if (slot is < 0 or >= SlotCount) throw new ArgumentOutOfRangeException(nameof(slot));
        Active = slot;
    }

    public void Update(int slot, Melody melody) => _slots[slot] = melody;

    public bool IsDirty(int slot) => !_slots[slot].SameMusic(_saved[slot]);

    public SoundPack Capture() => SoundPack.Capture(Active, _slots);

    public SoundPack CaptureSaved() => SoundPack.Capture(Active, _saved);

    /// <summary>A pack read from disk: every slot is replaced and counts as saved.</summary>
    public void Open(SoundPack pack)
    {
        pack.Validate();
        Array.Copy(Copies(pack.Slots), _slots, SlotCount);
        _saved = Copies(pack.Slots);
        Active = pack.Active;
    }

    /// <summary>The draft of the last session; without a saved copy every slot counts as saved.</summary>
    public void Recover(SoundPack draft, SoundPack? lastSaved)
    {
        draft.Validate();
        lastSaved?.Validate();
        Array.Copy(Copies(draft.Slots), _slots, SlotCount);
        _saved = Copies(lastSaved?.Slots ?? draft.Slots);
        Active = draft.Active;
    }

    public void MarkSaved() => _saved = Copies(_slots);

    public void MarkSaved(int slot) => _saved[slot] = _slots[slot].Copy();

    /// <summary>Writes all three slots and marks them saved only after the file was written.</summary>
    public SoundPack SaveTo(string path)
    {
        var pack = Capture();
        pack.Save(path);
        MarkSaved();
        return pack;
    }

    private static Melody[] Copies(IEnumerable<Melody> slots) => slots.Select(s => s.Copy()).ToArray();
}
