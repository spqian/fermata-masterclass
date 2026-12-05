using System.Globalization;
using System.Xml.Linq;
using Fermata.Core.Models;

namespace Fermata.Score;

public sealed class MusicXmlScoreReader
{
    private static readonly IReadOnlyDictionary<string, int> Steps = new Dictionary<string, int>
        { ["C"] = 0, ["D"] = 2, ["E"] = 4, ["F"] = 5, ["G"] = 7, ["A"] = 9, ["B"] = 11 };
    private static readonly string[] FlatOrder = ["Bb", "Eb", "Ab", "Db", "Gb", "Cb", "Fb"];
    private static readonly string[] SharpOrder = ["F#", "C#", "G#", "D#", "A#", "E#", "B#"];

    public VerifiedScore Read(string musicXml, string? masterclassId = null, string provenance = "audiveris") =>
        ReadDocument(musicXml, masterclassId, provenance).Score;

    internal Reading ReadDocument(string musicXml, string? masterclassId, string provenance = "audiveris")
    {
        var root = XDocument.Parse(musicXml).Root;
        if (root?.Name.LocalName != "score-partwise")
            throw new InvalidDataException("Expected a partwise MusicXML document.");
        var parts = Children(root, "part").ToArray();
        var state = new ParseState();
        foreach (var part in parts)
            ReadPart(part, state);
        var notes = state.Events.Select(e => e.ToNote(provenance)).OrderBy(n => n.Measure).ThenBy(n => n.BeatInBar).ToArray();
        var number = 0;
        var measures = Children(parts.FirstOrDefault(), "measure").Select(m => new MeasureMark(
            number = MeasureNumber(m, number + 1), Child(m, "print")?.Attribute("new-system")?.Value == "yes",
            Child(m, "print")?.Attribute("new-page")?.Value == "yes",
            state.Positions.TryGetValue(number, out var positions) ? Summarize(positions) : null)).ToArray();
        return new Reading(new VerifiedScore { MasterclassId = masterclassId, Notes = notes, KeySignature = state.InitialKey }, measures);
    }

    private static void ReadPart(XElement part, ParseState state)
    {
        var staffCount = 1;
        state.Divisions = 1;
        state.Keys.Clear();
        var number = 0;
        foreach (var measure in Children(part, "measure"))
        {
            number = MeasureNumber(measure, number + 1);
            staffCount = Math.Max(staffCount, ReadMeasure(measure, number, state));
        }
        state.StaffOffset += staffCount;
    }

    private static int ReadMeasure(XElement measure, int number, ParseState state)
    {
        state.Cursor = 0;
        state.Last = null;
        var staffCount = 1;
        (double X, double Y)? preceding = null;
        foreach (var node in measure.Nodes())
        {
            if (node is XComment comment)
                preceding = ReadImagePosition(comment) ?? preceding;
            if (node is not XElement element)
                continue;
            staffCount = Math.Max(staffCount, element.Name.LocalName switch
            {
                "attributes" => ReadAttributes(element, state),
                "backup" => Move(state, -Duration(element, state)),
                "forward" => Move(state, Duration(element, state)),
                "note" => ReadNote(element, number, state, preceding),
                _ => 1
            });
            preceding = null;
        }
        return staffCount;
    }

    private static (double X, double Y)? ReadImagePosition(XComment comment)
    {
        var text = comment.Value.AsSpan().Trim();
        if (!text.StartsWith("imgpos:", StringComparison.Ordinal))
            return null;
        text = text[7..];
        var comma = text.IndexOf(',');
        return comma >= 0 &&
            double.TryParse(text[..comma], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
            double.TryParse(text[(comma + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
            double.IsFinite(x) && double.IsFinite(y) ? (x, y) : null;
    }

    private static MeasurePosition Summarize(List<(double X, double Y)> positions)
    {
        var ys = positions.Select(p => p.Y).Order().ToArray();
        var median = (ys[(ys.Length - 1) / 2] + ys[ys.Length / 2]) / 2;
        return new MeasurePosition(positions.Min(p => p.X), positions.Max(p => p.X), median, ys[0], ys[^1]);
    }

    private static int ReadAttributes(XElement attributes, ParseState state)
    {
        state.Divisions = Math.Max(1, Int(Child(attributes, "divisions")?.Value, state.Divisions));
        foreach (var key in Children(attributes, "key").Where(k => Child(k, "fifths") is not null))
        {
            var signature = new ScoreKeySignature(Int(Child(key, "fifths")?.Value, 0), Child(key, "mode")?.Value);
            state.Keys[Int(key.Attribute("number")?.Value, 0)] = signature;
            state.InitialKey ??= signature;
        }
        return Int(Child(attributes, "staves")?.Value, 1);
    }

    private static int ReadNote(XElement note, int measure, ParseState state, (double X, double Y)? preceding)
    {
        var position = note.Nodes().OfType<XComment>().Select(ReadImagePosition).FirstOrDefault(p => p.HasValue) ?? preceding;
        if (position is { } point)
        {
            if (!state.Positions.TryGetValue(measure, out var positions))
                state.Positions.Add(measure, positions = []);
            positions.Add(point);
        }
        var chord = Child(note, "chord") is not null;
        var grace = Child(note, "grace") is not null;
        var duration = Duration(note, state);
        var staff = Math.Max(1, Int(Child(note, "staff")?.Value, 1));
        var beat = 1 + state.Cursor;
        _ = Move(state, chord || grace ? 0 : duration);
        var pitch = Child(note, "pitch");
        if (pitch is null)
        {
            state.Last = null;
            return staff;
        }
        var key = state.Keys.GetValueOrDefault(staff) ?? state.Keys.GetValueOrDefault(0);
        var voice = Child(note, "voice")?.Value ?? "1";
        var scoreEvent = chord && state.Last is { } last
            ? last
            : new NoteEvent(measure, beat, duration, state.StaffOffset + staff - 1, voice, key);
        if (!ReferenceEquals(scoreEvent, state.Last))
            state.Events.Add(scoreEvent);
        state.Last = scoreEvent;
        scoreEvent.Add(pitch, note, key, grace, position);
        return staff;
    }

    private static (int Midi, string Name) ParsePitch(XElement pitch, ScoreKeySignature? key)
    {
        var step = Child(pitch, "step")?.Value ?? "";
        var alter = Int(Child(pitch, "alter")?.Value, 0);
        var octave = Int(Child(pitch, "octave")?.Value, 4);
        var midi = 12 * (octave + 1) + Steps[step] + alter;
        var fifths = Math.Clamp(key?.Fifths ?? 0, -7, 7);
        var spelling = alter == 0 ? null : (fifths < 0 ? FlatOrder : SharpOrder)
            .Take(Math.Abs(fifths)).FirstOrDefault(name => (PitchClass(name) + 12) % 12 == midi % 12);
        return spelling is null
            ? (midi, FormattableString.Invariant($"{step}{new string(alter < 0 ? 'b' : '#', Math.Abs(alter))}{octave}"))
            : (midi, FormattableString.Invariant($"{spelling}{(midi - PitchClass(spelling)) / 12 - 1}"));
    }

    private static int PitchClass(string name) => Steps[name[..1]] + (name[1] == 'b' ? -1 : 1);
    private static int Move(ParseState state, double duration) { state.Cursor += duration; return 1; }
    private static double Duration(XElement e, ParseState state) =>
        double.TryParse(Child(e, "duration")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value / state.Divisions : 0;
    private static int Int(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : fallback;
    private static int MeasureNumber(XElement e, int fallback) => Int(e.Attribute("number")?.Value, fallback);
    private static XElement? Child(XElement? parent, string name) => Children(parent, name).FirstOrDefault();
    private static IEnumerable<XElement> Children(XElement? parent, string name) =>
        parent?.Elements().Where(e => e.Name.LocalName == name) ?? [];

    internal static string NoteId(int measure, double beat, IReadOnlyList<string> names) =>
        FormattableString.Invariant($"m{measure}_b{beat:F2}_{string.Join('+', names.Order(StringComparer.Ordinal))}");

    internal sealed record MeasurePosition(double MinX, double MaxX, double MedianY, double MinY, double MaxY);
    internal sealed record MeasureMark(int Number, bool NewSystem, bool NewPage, MeasurePosition? ImagePos = null);
    internal sealed record Reading(VerifiedScore Score, IReadOnlyList<MeasureMark> Measures);

    private sealed class ParseState
    {
        public int Divisions = 1;
        public int StaffOffset;
        public double Cursor;
        public ScoreKeySignature? InitialKey;
        public NoteEvent? Last;
        public Dictionary<int, ScoreKeySignature> Keys { get; } = [];
        public List<NoteEvent> Events { get; } = [];
        public Dictionary<int, List<(double X, double Y)>> Positions { get; } = [];
    }

    private sealed class NoteEvent(int measure, double beat, double duration, int staff, string voice, ScoreKeySignature? key)
    {
        private readonly List<(int Midi, string Name)> pitches = [];
        private readonly List<string> ornaments = [];
        private readonly List<string> ties = [];
        private readonly List<string> articulations = [];
        public double? ImgX { get; private set; }
        public double? ImgY { get; private set; }

        public void Add(XElement pitch, XElement note, ScoreKeySignature? signature, bool grace, (double X, double Y)? position)
        {
            ImgX ??= position?.X;
            ImgY ??= position?.Y;
            pitches.Add(ParsePitch(pitch, signature));
            var notations = Children(note, "notations").SelectMany(e => e.Elements()).ToArray();
            ornaments.AddRange(notations.Where(e => e.Name.LocalName == "ornaments").SelectMany(e => e.Elements())
                .Select(e => e.Name.LocalName).Select(name => name == "trill-mark" ? "trill" : name));
            if (grace)
                ornaments.Add("grace");
            ties.AddRange(Children(note, "tie").Concat(notations.Where(e => e.Name.LocalName == "tied"))
                .Select(e => e.Attribute("type")?.Value).OfType<string>());
            articulations.AddRange(notations.Where(e => e.Name.LocalName == "articulations").SelectMany(e => e.Elements())
                .Concat(notations.Where(e => e.Name.LocalName == "fermata")).Select(e => e.Name.LocalName));
        }

        public VerifiedNote ToNote(string provenance)
        {
            var sorted = pitches.Distinct().OrderBy(p => p.Midi).ThenBy(p => p.Name, StringComparer.Ordinal).ToArray();
            var names = sorted.Select(p => p.Name).ToArray();
            return new VerifiedNote
            {
                NoteId = NoteId(measure, beat, names),
                Measure = measure, BeatInBar = beat, PitchMidi = sorted.Select(p => p.Midi).ToArray(),
                Names = names, DurationBeats = duration, StaffIndex = staff, Voice = voice, KeySignature = key,
                Ornaments = ornaments.Distinct().ToArray(), Ties = ties.Distinct().ToArray(),
                Articulations = articulations.Distinct().ToArray(), Provenance = provenance, ImgX = ImgX, ImgY = ImgY
            };
        }
    }
}
