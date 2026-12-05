namespace Fermata.Score.Tests;

public sealed class MusicXmlScoreReaderTests
{
    private const string MusicXml = """
            <!DOCTYPE score-partwise SYSTEM "http://www.musicxml.org/dtds/partwise.dtd">
            <score-partwise xmlns="urn:musicxml"><part id="P1">
              <measure number="12">
                <attributes><divisions>4</divisions><key><fifths>-2</fifths><mode>minor</mode></key><staves>2</staves></attributes>
                <note><pitch><step>A</step><alter>1</alter><octave>4</octave></pitch><duration>4</duration><tie type="start"/>
                  <notations><ornaments><trill-mark/><inverted-mordent/></ornaments><articulations><staccato/></articulations></notations>
                </note>
                <note><chord/><pitch><step>D</step><alter>1</alter><octave>5</octave></pitch><duration>4</duration></note>
                <note><rest/><duration>4</duration></note>
                <note><grace/><pitch><step>F</step><alter>1</alter><octave>5</octave></pitch></note>
                <note><pitch><step>G</step><octave>5</octave></pitch><duration>4</duration></note>
                <backup><duration>12</duration></backup><forward><duration>2</duration></forward>
                <note><pitch><step>G</step><octave>3</octave></pitch><duration>2</duration><voice>2</voice><staff>2</staff></note>
              </measure>
              <measure number="13">
                <note><pitch><step>B</step><alter>-1</alter><octave>4</octave></pitch><duration>8</duration>
                  <notations><tied type="stop"/><fermata/><articulations><accent/><tenuto/></articulations><ornaments><turn/><mordent/></ornaments></notations>
                </note>
              </measure>
              <measure number="14"><attributes><key><fifths>1</fifths><mode>major</mode></key></attributes>
                <note><pitch><step>G</step><alter>-1</alter><octave>4</octave></pitch><duration>4</duration></note>
              </measure>
            </part></score-partwise>
            """;

    [Fact]
    public void ReadsChordsNotationAndIndependentVoicePositions()
    {
        var score = new MusicXmlScoreReader().Read(MusicXml);
        Assert.Equal(-2, score.KeySignature?.Fifths);
        Assert.Equal("minor", score.KeySignature?.Mode);
        Assert.Equal(6, score.Notes.Count);
        var chord = score.Notes[0];
        Assert.Equal([70, 75], chord.PitchMidi);
        Assert.Equal(["Bb4", "Eb5"], chord.Names);
        Assert.Equal("m12_b1.00_Bb4+Eb5", chord.NoteId);
        Assert.Equal(["trill", "inverted-mordent"], chord.Ornaments);
        Assert.Equal(["start"], chord.Ties);
        Assert.Equal(["staccato"], chord.Articulations);
        Assert.Equal("audiveris", chord.Provenance);
        var secondVoice = score.Notes[1];
        Assert.Equal("m12_b1.50_G3", secondVoice.NoteId);
        Assert.Equal("2", secondVoice.Voice);
        Assert.Equal(1, secondVoice.StaffIndex);
        Assert.Equal(.5, secondVoice.DurationBeats);
        Assert.Equal(["grace"], score.Notes[2].Ornaments);
        Assert.Equal(3, score.Notes[3].BeatInBar);
        Assert.Equal(["stop"], score.Notes[4].Ties);
        Assert.Equal(["accent", "tenuto", "fermata"], score.Notes[4].Articulations);
        Assert.Equal(["turn", "mordent"], score.Notes[4].Ornaments);
        Assert.Equal("m14_b1.00_F#4", score.Notes[5].NoteId);
        Assert.Equal(1, score.Notes[5].KeySignature?.Fifths);
    }

    [Fact]
    public void ReadsSiblingAndChildImagePositionsWithoutCarryingThemToTheNextNote()
    {
        var reading = new MusicXmlScoreReader().ReadDocument("""
            <score-partwise><part id="P1"><measure number="12">
              <!-- imgpos: 486, 362 -->
              <note><pitch><step>A</step><octave>4</octave></pitch><duration>1</duration></note>
              <note><!-- imgpos: 512.5, 358 -->
                <pitch><step>B</step><octave>4</octave></pitch><duration>1</duration>
              </note>
              <!-- imgpos: invalid, 349 -->
              <note><pitch><step>C</step><octave>5</octave></pitch><duration>1</duration></note>
              <note><!-- imgpos: 540, 351 --><rest/><duration>1</duration></note>
            </measure></part></score-partwise>
            """, "score", provenance: "homr");

        Assert.All(reading.Score.Notes, n => Assert.Equal("homr", n.Provenance));
        Assert.Equal((486d, 362d), (reading.Score.Notes[0].ImgX, reading.Score.Notes[0].ImgY));
        Assert.Equal((512.5, 358d), (reading.Score.Notes[1].ImgX, reading.Score.Notes[1].ImgY));
        Assert.Null(reading.Score.Notes[2].ImgX);
        Assert.Null(reading.Score.Notes[2].ImgY);
        Assert.Equal(new MusicXmlScoreReader.MeasurePosition(486, 540, 358, 351, 362),
            Assert.Single(reading.Measures).ImagePos);
    }
}
