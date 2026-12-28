using System.Threading.Channels;

namespace PhoneBox.Agent;

/// <summary>
/// Call coach: while a call plays on this computer, the phone shows what the others just said, a question to ask next and
/// which topics are still open. It hears only what the computer plays, never a microphone.
/// <list type="bullet">
/// <item>Off unless the widget's "Let this phone start listening" option is on, on an enabled page of this phone. It
/// starts only on a tap, after the phone asked whether everyone in the call knows; nothing starts it by itself.</item>
/// <item>It ends on Stop, when the phone has not asked for <see cref="LeaseMs"/>, when the option, the widget, the servers
/// or the phone's access change, and after <see cref="MaxHours"/> hours.</item>
/// <item>The sound goes to the speech server and the text to the chat server set in Settings, and nowhere else. Both live
/// in memory only and are dropped at the end. Neither is logged.</item>
/// </list>
/// </summary>
public sealed class Coach : IDisposable
{
    public const string WidgetType = "coach";
    internal const int MaxTopics = 8, MaxSaid = 8000, ShownLines = 4;
    internal const int MaxHours = 4;
    internal int LeaseMs { get; init; } = 45_000;
    internal int CheckMs { get; init; } = 1000;
    /// <summary>The least time between two questions: long enough to read one and say it.</summary>
    /// <summary>The output being heard, where the capture stays on it after the default one changed; null when unknown.</summary>
    internal Func<CancellationToken, Task<string?>> Output { get; init; } = _ => Task.FromResult<string?>(null);
    internal int HoldMs { get; init; } = 8000;

    /// <summary>Two seconds: a packet without data comes every half second of silence.</summary>
    private const int SilentPackets = 4;

    private readonly ConfigStore _config;
    private readonly Func<CancellationToken, IAsyncEnumerable<DeckAudioPacket>> _hear;
    private readonly Func<CancellationToken, Task<string?>> _unavailable;
    private readonly CoachModel _model;
    private readonly ILogger _log;
    private readonly Lock _gate = new();
    private Session? _session;

    public Coach(ConfigStore config, ControlDeck deck, ILogger<Coach> log) : this(config, deck.Hear, deck.HearUnavailable, new CoachModel(), log) => Output = deck.HearsOutput;

    internal Coach(ConfigStore config, Func<CancellationToken, IAsyncEnumerable<DeckAudioPacket>> hear, Func<CancellationToken, Task<string?>> unavailable, CoachModel model, ILogger log) =>
        (_config, _hear, _unavailable, _model, _log) = (config, hear, unavailable, model, log);

    private sealed record Line(int Id, string Text);

    private sealed class Session(string device, string widget, string setup, List<string> topics, string goal, string? language, CoachConfig servers, Func<bool> authorized)
    {
        public readonly string Device = device, Widget = widget, Setup = setup, Goal = goal;
        public readonly string? Language = language;
        public readonly List<string> Topics = topics;
        public readonly CoachConfig Servers = servers;
        public readonly Func<bool> Authorized = authorized;
        public readonly CancellationTokenSource End = new();
        public readonly long Started = Environment.TickCount64;
        public long Asked = Environment.TickCount64;
        public readonly List<Line> Said = [];
        public readonly List<string> Questions = [];
        public readonly bool[] Covered = new bool[topics.Count];
        public readonly bool?[] ByHand = new bool?[topics.Count];
        public int LineId, QuestionId;
        public string Question = "", Quote = "";
        public bool Hearing, Thinking;
        public string? Error, ErrorFrom;
        // one waiting signal is enough: the question is always asked about everything said until then
        public readonly Channel<bool> Think = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        public volatile bool Hurry;
    }

    private WidgetConfig? Widget(AgentConfig c, string device, string? widget) => PanelWidgets.Find(c, device, widget, WidgetType);

    private static List<string> TopicsOf(WidgetConfig w) =>
        [.. w.Strings("topics").Select(t => Dictation.Clean(t)).Where(t => t.Length > 0).Select(t => t.Length > 60 ? t[..60] : t).Take(MaxTopics)];

    /// <summary>What must stay as it was at the start: a changed option or server ends the session.</summary>
    private static string SetupOf(CoachConfig c, WidgetConfig w) => string.Join('\n', [c.SpeechUrl, c.SpeechModel, c.SpeechKey, c.ChatUrl, c.ChatModel, c.ChatKey,
        c.AllowOnline.ToString(), w.Str("goal"), w.Str("language"), .. TopicsOf(w)]);

    /// <summary>Why it cannot start: "off" (the widget's option), "setup" (no speech server) or "online" (a server on the
    /// internet without the switch for it); null when it can.</summary>
    private static string? Blocked(CoachConfig c, WidgetConfig w) => w.Bool("control") != true ? "off" : c.SpeechUrl.Length == 0 ? "setup"
        : !c.AllowOnline && (CoachConfig.IsOnline(c.SpeechUrl) || CoachConfig.IsOnline(c.ChatUrl)) ? "online" : null;

    /// <summary>Where the sound and the text go, named on the phone before the start: hosts on the internet, or empty.</summary>
    private static List<string> OnlineHosts(CoachConfig c) =>
        [.. new[] { c.SpeechUrl, c.ChatUrl }.Where(u => u.Length > 0 && CoachConfig.IsOnline(u)).Select(u => new Uri(u).Host).Distinct()];

    public async Task<(int Status, string? Error)> Start(string device, string? widget, bool told, Func<bool> authorized, CancellationToken ct)
    {
        var c = _config.Get();
        if (Widget(c, device, widget) is not { } w || Blocked(c.Coach, w) is not null) return (403, "the call coach is off or not set up");
        if (!told) return (400, "everyone in the call must know first");
        if (await _unavailable(ct) is { } reason) return (503, reason);
        var s = new Session(device, widget!, SetupOf(c.Coach, w), TopicsOf(w), Dictation.Clean(w.Str("goal")), w.Str("language"), c.Coach, authorized);
        lock (_gate)
        {
            if (_session is not null) return (409, "the call coach is already listening");
            _session = s;
        }
        _ = Task.Run(() => Run(s), CancellationToken.None);
        return (200, null);
    }

    public bool Stop(string device, string? widget)
    {
        lock (_gate) return Mine(device, widget) is { } s && Finish(s);
    }

    /// <summary>The question was asked (or skipped): the next one comes at once and never repeats it.</summary>
    public bool Next(string device, string? widget)
    {
        lock (_gate)
        {
            if (Mine(device, widget) is not { } s) return false;
            (s.Question, s.Quote, s.Hurry) = ("", "", true);
            s.Think.Writer.TryWrite(true);
            return true;
        }
    }

    /// <summary>A topic ticked or unticked by hand stays that way.</summary>
    public bool Tick(string device, string? widget, int topic, bool on)
    {
        lock (_gate)
        {
            if (Mine(device, widget) is not { } s || topic < 0 || topic >= s.Topics.Count) return false;
            s.ByHand[topic] = on;
            return true;
        }
    }

    private Session? Mine(string device, string? widget) => _session is { } s && s.Device == device && s.Widget == widget ? s : null;

    private bool Finish(Session s)
    {
        if (_session == s) _session = null;
        try { s.End.Cancel(); } catch (ObjectDisposedException) { }
        return true;
    }

    /// <summary>What the phone draws. Asking keeps the session alive, so a phone that leaves ends it.</summary>
    public object? State(string device, string? widget)
    {
        var c = _config.Get();
        if (Widget(c, device, widget) is not { } w) return null;
        lock (_gate)
        {
            if (Mine(device, widget) is { } s)
            {
                s.Asked = Environment.TickCount64;
                return new
                {
                    state = s.Hearing ? "listening" : "starting",
                    seconds = (s.Asked - s.Started) / 1000,
                    online = OnlineHosts(s.Servers),
                    coach = s.Servers.ChatUrl.Length > 0,
                    said = s.Said.TakeLast(ShownLines).Select(l => new { id = l.Id, text = l.Text }).ToList(),
                    ask = s.Question.Length > 0 ? new { id = s.QuestionId, text = s.Question, quote = s.Quote } : null,
                    thinking = s.Thinking,
                    topics = s.Topics.Select((t, i) => new { text = t, done = s.ByHand[i] ?? s.Covered[i] }).ToList(),
                    error = s.Error,
                    errorFrom = s.ErrorFrom,
                };
            }
            return new
            {
                state = _session is not null ? "busy" : Blocked(c.Coach, w) ?? "ready",
                online = OnlineHosts(c.Coach),
                coach = c.Coach.ChatUrl.Length > 0,
                topics = TopicsOf(w).Select(t => new { text = t, done = false }).ToList(),
            };
        }
    }

    private async Task Run(Session s)
    {
        var ct = s.End.Token;
        // a server slower than the talk: the oldest waiting piece is dropped, so the screen stays with the call
        var pieces = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(6) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        _log.LogInformation("call coach: listening started");
        try { await await Task.WhenAny(Watch(s, ct), Hear(s, pieces.Writer, ct), Write(s, pieces.Reader, ct), Suggest(s, ct)); }
        catch (OperationCanceledException) { }
        catch (Exception e) { _log.LogWarning("call coach: ended by an error ({Type})", e.GetType().Name); } // never what was said
        finally
        {
            lock (_gate) { Finish(s); s.Said.Clear(); s.Questions.Clear(); s.Question = s.Quote = ""; }
            _log.LogInformation("call coach: listening ended");
        }
    }

    private async Task Watch(Session s, CancellationToken ct)
    {
        while (true)
        {
            await Task.Delay(CheckMs, ct);
            var c = _config.Get();
            var now = Environment.TickCount64;
            long asked;
            lock (_gate) asked = s.Asked;
            if (now - asked > LeaseMs || now - s.Started > MaxHours * 3600_000L || !s.Authorized()) return;
            if (Widget(c, s.Device, s.Widget) is not { } w || Blocked(c.Coach, w) is not null || SetupOf(c.Coach, w) != s.Setup) return;
        }
    }

    private async Task Hear(Session s, ChannelWriter<byte[]> pieces, CancellationToken ct)
    {
        // headphones plugged in during a call: on Windows the capture ends when the default output changes, on Linux it goes
        // on, silent, on the old one: so in a silence the default output is looked up, and followed when it is another one.
        // Opening the capture again for no reason can disturb what the call itself plays
        for (var failed = 0; ; failed++)
        {
            var cutter = new SpeechCutter();
            var silent = 0;
            var moved = false;
            var output = await Output(ct);
            try
            {
                await foreach (var packet in _hear(ct).WithCancellation(ct))
                {
                    failed = 0;
                    if (!s.Hearing) lock (_gate) { s.Hearing = true; if (s.ErrorFrom == "sound") s.Error = s.ErrorFrom = null; }
                    foreach (var piece in cutter.Feed(packet)) pieces.TryWrite(piece);
                    silent = packet.Data is null ? silent + 1 : 0;
                    if (silent < SilentPackets) continue;
                    silent = 0;
                    var now = await Output(ct);
                    output ??= now;
                    if (moved = now is not null && now != output) break;
                }
            }
            catch (ListenDeviceUnavailableException) { }
            if (moved) { failed = -1; continue; }
            lock (_gate) { s.Hearing = false; if (failed > 0) (s.Error, s.ErrorFrom) = ("unreachable", "sound"); }
            await Task.Delay(Math.Min(1000 * (failed + 1), 5000), ct);
        }
    }

    private async Task Write(Session s, ChannelReader<byte[]> pieces, CancellationToken ct)
    {
        await foreach (var wav in pieces.ReadAllAsync(ct))
        {
            string text;
            try { text = await _model.Transcribe(s.Servers, s.Language, wav, ct); }
            catch (CoachException e) { Failed(s, "speech", e.Kind); continue; }
            lock (_gate)
            {
                if (s.ErrorFrom == "speech") s.Error = s.ErrorFrom = null;
                if (text.Length == 0) continue;
                s.Said.Add(new(++s.LineId, text));
                while (s.Said.Count > 1 && s.Said.Sum(l => l.Text.Length) > MaxSaid) s.Said.RemoveAt(0);
            }
            s.Think.Writer.TryWrite(true);
        }
    }

    private async Task Suggest(Session s, CancellationToken ct)
    {
        if (s.Servers.ChatUrl.Length == 0) { await Task.Delay(Timeout.Infinite, ct); return; }
        await foreach (var _ in s.Think.Reader.ReadAllAsync(ct))
        {
            s.Hurry = false;
            List<string> said;
            List<string> before;
            lock (_gate)
            {
                if (s.Said.Count == 0) continue;
                said = [.. s.Said.Select(l => l.Text)];
                before = [.. s.Questions.TakeLast(20)];
                s.Thinking = true;
            }
            try
            {
                var idea = await _model.Next(s.Servers, s.Goal, s.Topics, before, said, s.Language, ct);
                lock (_gate)
                {
                    if (s.ErrorFrom == "chat") s.Error = s.ErrorFrom = null;
                    foreach (var i in idea.Covered) s.Covered[i] = true;
                    var known = s.Questions.Any(q => CoachModel.Plain(q) == CoachModel.Plain(idea.Ask));
                    if (idea.Ask.Length > 0 && !known)
                    {
                        s.Questions.Add(idea.Ask);
                        (s.Question, s.Quote) = (idea.Ask, idea.Quote);
                        s.QuestionId++;
                    }
                }
            }
            catch (CoachException e) { Failed(s, "chat", e.Kind); }
            finally { lock (_gate) s.Thinking = false; }
            for (var waited = 0; waited < HoldMs && !s.Hurry; waited += 100) await Task.Delay(100, ct);
        }
    }

    private void Failed(Session s, string from, string kind)
    {
        lock (_gate)
        {
            if (s.Error != kind || s.ErrorFrom != from) _log.LogWarning("call coach: the {From} server: {Kind}", from, kind);
            (s.Error, s.ErrorFrom) = (kind, from);
        }
    }

    public void Dispose()
    {
        lock (_gate) if (_session is { } s) Finish(s);
        _model.Dispose();
    }
}
