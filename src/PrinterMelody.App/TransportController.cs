using PrinterMelody.Core;
using static PrinterMelody.Core.Localizer;

namespace PrinterMelody.App;

internal enum TransportState { Stopped, Playing, Paused }

/// <summary>The audio side of the transport. <see cref="Previewer"/> plays through the sound card.</summary>
internal interface IPreviewPlayer
{
    bool IsPlaying { get; }
    bool IsPaused { get; }
    double CurrentBeat { get; }
    void PlayPhrase(Melody melody, double startBeat, BeatRange? range, bool repeat, bool click, Action? onFinished);
    void Pause();
    void Resume();
    void Stop();
}

/// <summary>
/// Draft playback, auditions (library melodies and reference A) and the seek position. Knows nothing
/// about the window: it reports every change through <see cref="Changed"/> and errors through <see cref="Failed"/>.
/// </summary>
internal sealed class TransportController
{
    private readonly IPreviewPlayer _player;
    private readonly Action<Action> _post;
    private int _generation;

    /// <param name="post">Runs a callback of the audio thread on the UI thread.</param>
    public TransportController(IPreviewPlayer player, Action<Action> post)
    {
        _player = player;
        _post = post;
    }

    /// <summary>True while a library melody or reference A plays instead of the draft.</summary>
    public bool Audition { get; private set; }

    public bool Loop { get; set; }

    /// <summary>Where Play starts the draft when nothing is playing.</summary>
    public double SeekBeat { get; set; }

    public TransportState State => _player.IsPlaying ? TransportState.Playing
        : _player.IsPaused ? TransportState.Paused : TransportState.Stopped;

    public bool DraftPlaying => _player.IsPlaying && !Audition;

    public event Action? Changed;
    public event Action<string>? Failed;

    /// <summary>Plays the draft, or an audition that leaves the draft untouched.</summary>
    /// <param name="once">Plays this range one time, ignoring the loop.</param>
    public bool Start(Melody melody, bool audition, double startBeat, BeatRange? loopRegion, bool click, BeatRange? once = null)
    {
        if (melody.Notes.Count == 0)
        {
            Failed?.Invoke(T("Add notes on the piano roll first."));
            return false;
        }
        if (startBeat >= melody.Notes.Sum(n => n.Beats)) startBeat = 0;
        int id = ++_generation;
        Audition = audition;
        var range = once ?? (Loop && !audition ? loopRegion : null);
        bool repeat = Loop && !audition && !once.HasValue;
        try
        {
            _player.PlayPhrase(melody, startBeat, range, repeat, click && !audition, () => _post(() =>
            {
                // A callback from an earlier stop or seek must not end a newer playback.
                if (id == _generation) Stop();
            }));
            Changed?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            Stop();
            Failed?.Invoke(F("Audio preview failed: {0}", ex.Message));
            return false;
        }
    }

    public void Stop()
    {
        _generation++;
        _player.Stop();
        Audition = false;
        SeekBeat = 0;
        Changed?.Invoke();
    }

    /// <summary>Space: an audition gives way to the draft; otherwise pause, resume, or start at the seek position.</summary>
    public void TogglePlay(Func<Melody> draft, BeatRange? loopRegion, bool click)
    {
        if (Audition)
        {
            Stop();
            Start(draft(), false, 0, loopRegion, click);
        }
        else if (_player.IsPlaying)
        {
            _player.Pause();
            Changed?.Invoke();
        }
        else if (_player.IsPaused)
        {
            _player.Resume();
            Changed?.Invoke();
        }
        else Start(draft(), false, SeekBeat, loopRegion, click);
    }

    /// <summary>Back to the start; a playing draft keeps playing from there.</summary>
    public void Rewind(Func<Melody> draft, BeatRange? loopRegion, bool click)
    {
        bool resume = DraftPlaying;
        Stop();
        if (resume) Start(draft(), false, 0, loopRegion, click);
    }

    /// <summary>Moves the playhead. A playing draft continues from the new beat; anything else stops there.</summary>
    public void Seek(double beat, Func<Melody> draft, BeatRange? loopRegion, bool click)
    {
        bool restart = DraftPlaying;
        if (_player.IsPaused || Audition) Stop();
        SeekBeat = beat;
        if (restart) Start(draft(), false, beat, loopRegion, click);
    }

    /// <summary>Restarts a playing draft so an edit, a loop or a range change is heard at once.</summary>
    public void Refresh(Func<Melody> draft, double fromBeat, BeatRange? loopRegion, bool click)
    {
        if (DraftPlaying) Start(draft(), false, fromBeat, loopRegion, click);
        else if (_player.IsPaused || Audition) Stop();
    }
}
