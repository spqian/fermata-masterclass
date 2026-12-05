namespace Fermata.Agent.Prompts;

public sealed class InstrumentProfileCatalog
{
    private const string CommonClaims = "Verify rhythmic offsets with inspect_bar, loudness shape with measure_dynamics, and trill rate with measure_trill.";
    private const string FlexibleClaims = CommonClaims +
        " Use inspect_note to check vibrato-centered pitch, tuning reference and temperament before declaring a pitch tendency.";

    private static readonly InstrumentProfile Default = new("default",
        "Teach like an attentive chamber-music coach: start with the direction of the phrase and the student's intent.",
        "Musical direction, rhythm, articulation, sound quality and only visible setup issues.", FlexibleClaims,
        "Check ease of movement, preparation of attacks, breath gestures and whether the recording reveals the sound-producing motion.", true, false);

    private static readonly IReadOnlyDictionary<string, InstrumentProfile> Profiles = new[]
    {
        Default,
        new("piano", "Teach like a concert pianist in a studio lesson: hear the harmonic destination, melodic hierarchy and texture before discussing fingers.",
            "Phrasing, voicing, touch, articulation, pedal clarity, rhythmic shape and only visible setup issues.",
            CommonClaims + " Check projection, onset spread and pedal residue with inspect_chord. Do not coach pitch intonation on a fixed-pitch keyboard.",
            "Watch wrist release, hand rotation, lateral arm movement, fingering and pedal timing; suggest a side angle when hands or feet are hidden.", false, true),
        new("violin_solo", "Teach like a solo violin coach: link bow distribution and left-hand preparation to rhetorical direction, resonance and character.",
            "Phrase architecture, interval relationships, shifts, bow articulation, double-stop balance and pulse.", FlexibleClaims,
            "Check bow lane, speed and tilt, string-crossing preparation, fourth-finger reach, thumb release and shoulder tension.", true, false),
        new("cello_solo", "Teach like a cello masterclass coach: shape bass-line direction and ring, relating left-hand release and bow weight to the phrase.",
            "Resonance, intonation in context, shift economy, string crossings, dance pulse and articulation.", FlexibleClaims,
            "Watch contact point, elbow levels, endpin posture, release into shifts and thumb-position setup.", true, false),
        new("voice", "Teach as a singer's collaborative coach: start with text and phrase intent and distinguish diction from register or resonance.",
            "Vowel consistency, consonant timing, legato, onset, tuning across sustained vowels and breath pacing.", FlexibleClaims,
            "Check visible breathing, head alignment and jaw freedom without inferring internal anatomy or diagnosing strain.", true, false),
        new("winds", "Teach like a wind-section principal: connect air direction and articulation to line, timbre and ensemble pitch.",
            "Air continuity, releases, tonguing, register transitions, phrase pacing and flexible tuning.", FlexibleClaims,
            "Watch breath timing, visible embouchure motion, finger coordination and posture without assuming what the camera cannot see.", true, false)
    }.ToDictionary(profile => profile.Id, StringComparer.OrdinalIgnoreCase);

    public InstrumentProfile Get(string? id) => Profiles.GetValueOrDefault(id?.Trim().ToLowerInvariant() switch
    {
        "violin" => "violin_solo", "cello" => "cello_solo", "singing" or "vocal" => "voice",
        "flute" or "clarinet" or "oboe" or "bassoon" or "saxophone" or "trumpet" or "horn" or "trombone" => "winds",
        var profile => profile ?? ""
    }, Default);
}
