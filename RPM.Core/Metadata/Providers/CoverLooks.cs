using RPM.Core.Library;

namespace RPM.Core.Metadata.Providers;

/// <summary>What a generated playlist should search for.</summary>
/// <param name="Query">The words. These are never the playlist's own name. See
/// <see cref="CoverLooks.Look"/> for the reason.</param>
public readonly record struct CoverLook(string Query);

/// <summary>
/// What each generated playlist searches for.
///
/// <para><b>Nothing in the app searches at runtime. This table still makes the choice.</b> The pictures are
/// picked once and shipped, so they do not depend on a search key at run time. See
/// <c>scripts/playlist-photos.json</c>. Each entry there carries the words from this table that found it.
/// So a line changed here means a picture that no longer matches what its list asks for.
/// <c>PlaylistPhotoTests</c> checks this.</para>
///
/// <para><b>No museum source.</b> The Metropolitan Museum of Art is not used. Searched one word at a time,
/// it returns four brown nineteenth-century canvases that look like one picture at cover size.</para>
/// </summary>
public static class CoverLooks
{
    /// <summary>
    /// What one generated playlist searches for: its own words where the pair has them, and its mood's
    /// words where it does not.
    ///
    /// <para>Only the moods have a look at all. The lists about listening describe a shelf, not a
    /// feeling. There is no honest picture search for "songs you have not played".</para>
    /// </summary>
    public static CoverLook? Look(SmartPlaylistId id)
    {
        if (Mood(id.Kind) is not { } mood)
            return null;

        if (id.Decade > 0)
        {
            // A decade's own list, and each genre in it, has words of its own. A mood in a decade composes
            // them from the decade and a scene.
            if (id.Kind == SmartPlaylistKind.Decade && Charts.TryGetValue((id.Decade, id.Genre), out var chart))
                return new CoverLook(chart);
            return InThe(id.Kind) is { } scene ? new CoverLook($"{id.Decade}s {scene}") : null;
        }

        return id.Genre is { } genre && Within.TryGetValue((id.Kind, genre), out var words)
            ? new CoverLook(words)
            : new CoverLook(mood);
    }

    /// <summary>
    /// What a mood looks like in a given decade, once the decade itself is put in front of it.
    ///
    /// <para><b>Composed, not written out for each decade.</b> A genre needs a table, because no rule turns
    /// "Danceable" and "Blues" into "roadhouse bar interior night". A decade needs no table, because the
    /// decade is the search term. The image index holds many photographs tagged by period. "1970s" in front
    /// of a plain scene is a query that works well. Eighteen lines that say the same three things with a
    /// different number in front would be a table nobody could keep correct.</para>
    ///
    /// <para>The scenes carry a period on purpose, such as a room, a stage or a floor. Those are what a
    /// decade changes the look of. "1970s drifting clouds" would be a search about clouds.
    /// </para>
    ///
    /// <para>Null for a kind with no per-decade form, which is <see cref="SmartPlaylistKind.Sleep"/>. It
    /// has no decade rows (see <see cref="SmartPlaylists.BrokenOutByEra"/>), so nothing should ask. An
    /// answer with a picture would invent a list.</para>
    /// </summary>
    private static string? InThe(SmartPlaylistKind kind) => kind switch
    {
        SmartPlaylistKind.Calm => "living room interior",
        SmartPlaylistKind.Energetic => "concert stage",
        SmartPlaylistKind.Danceable => "dancefloor lights",
        SmartPlaylistKind.Focus => "desk lamp at night",

        // A decade's own list with no line in Charts. The list is a chart, not a mood. A shop full of the
        // records people were buying shows that.
        SmartPlaylistKind.Decade => "record shop interior",

        // The room the music is written for. Not a musician and not an instrument. Keys are the one thing
        // every classical record has, and a picture of an empty hall never shows a face.
        SmartPlaylistKind.Classical => "empty concert hall seats",
        _ => null,
    };

    /// <summary>
    /// What each decade's own list ("Best of the 60's") and each genre in a decade ("Decade in Blues: 60's")
    /// searches for.
    ///
    /// <para><b>Written out for each list.</b> These photographs were chosen one list at a time, so the words
    /// that found each one are written here, as in <see cref="Within"/>. They name a thing of the decade that
    /// can be photographed, never a person: a camper van for the sixties, a harmonica for sixties blues. A
    /// decade list with no line here asks for the decade's record shop (see <see cref="InThe"/>).</para>
    ///
    /// <para>Each line matches the query of its photograph in <c>scripts/playlist-photos.json</c>
    /// (<c>PlaylistPhotoTests</c>).</para>
    /// </summary>
    private static readonly Dictionary<(int Decade, string? Genre), string> Charts = new()
    {
        // ── The 1960s ──
        [(1960, null)] = "vw camper van vintage",
        [(1960, "Avant-Garde")] = "op art pattern",
        [(1960, "Blues")] = "vintage harmonica",
        [(1960, "Country")] = "pedal steel guitar",
        [(1960, "Electronic / Dance")] = "vintage oscilloscope",
        [(1960, "Folk")] = "acoustic guitar wooden chair",
        [(1960, "Funk")] = "brass trumpet closeup",
        [(1960, "Indie")] = "silver foil texture",
        [(1960, "Jazz")] = "double bass closeup",
        [(1960, "Latin")] = "copacabana sidewalk",
        [(1960, "Metal")] = "vintage guitar amp",
        [(1960, "Musical")] = "marquee light bulbs",
        [(1960, "Pop")] = "vintage telephone pastel",
        [(1960, "Punk")] = "old garage door",
        [(1960, "R&B")] = "old upright piano",
        [(1960, "Reggae")] = "colorful wooden shack caribbean",
        [(1960, "Religious")] = "old church pews",
        [(1960, "Rock")] = "vintage electric guitar sunburst",
        [(1960, "Soul")] = "vintage jukebox chrome",
        [(1960, "Soundtrack")] = "martini glass dark",
        [(1960, "World")] = "sitar instrument",
        // ── The 1970s ──
        [(1970, null)] = "70s wallpaper pattern",
        [(1970, "Avant-Garde")] = "autobahn night",
        [(1970, "Blues")] = "southern porch rocking chair",
        [(1970, "Classical")] = "sunlight shadows on wall",
        [(1970, "Country")] = "rusty pickup truck",
        [(1970, "Disco")] = "disco ball closeup",
        [(1970, "Electronic / Dance")] = "analog synthesizer",
        [(1970, "Folk")] = "acoustic guitar by window",
        [(1970, "Funk")] = "vintage bass guitar",
        [(1970, "Indie")] = "45 rpm single",
        [(1970, "Jazz")] = "foggy lake minimal",
        [(1970, "Latin")] = "bongo drums",
        [(1970, "Metal")] = "industrial factory smoke",
        [(1970, "Musical")] = "empty theater stage spotlight",
        [(1970, "Old School Hip Hop")] = "graffiti train vintage",
        [(1970, "Pop")] = "rainbow platform shoes",
        [(1970, "Punk")] = "safety pins",
        [(1970, "R&B")] = "radio dial glow",
        [(1970, "Reggae")] = "dub mixing console",
        [(1970, "Religious")] = "acoustic guitar beach",
        [(1970, "Rock")] = "stadium stage lights",
        [(1970, "Soul")] = "70s lounge orange",
        [(1970, "Soundtrack")] = "new york taxi 1970s",
        [(1970, "World")] = "african wax print fabric",
        // ── The 1980s ──
        [(1980, null)] = "cassette tapes colorful",
        [(1980, "Avant-Garde")] = "scrap metal texture",
        [(1980, "Blues")] = "worn electric guitar",
        [(1980, "Club")] = "club speakers neon",
        [(1980, "Country")] = "cowboy hat on wood",
        [(1980, "Disco")] = "neon geometric lights",
        [(1980, "Electronic / Dance")] = "drum machine buttons",
        [(1980, "Folk")] = "pint of stout pub table",
        [(1980, "Funk")] = "purple neon lights",
        [(1980, "Hip-Hop / Rap")] = "graffiti wall colorful",
        [(1980, "House")] = "old warehouse interior",
        [(1980, "Indie")] = "rainy manchester street",
        [(1980, "Jazz")] = "new orleans balcony",
        [(1980, "Latin")] = "pastel art deco",
        [(1980, "Metal")] = "flying v guitar",
        [(1980, "Musical")] = "crystal chandelier",
        [(1980, "Neo-Classical")] = "glass building reflections",
        [(1980, "Old School Hip Hop")] = "turntable needle",
        [(1980, "Pop")] = "retro tv static",
        [(1980, "Punk")] = "band flyers stapled pole",
        [(1980, "R&B")] = "roller skates on floor",
        [(1980, "Rap")] = "brownstone stoop",
        [(1980, "Reggae")] = "jamaica sound system",
        [(1980, "Religious")] = "sunbeams through clouds",
        [(1980, "Rock")] = "big drum kit spotlight",
        [(1980, "Soul")] = "satin fabric red",
        [(1980, "Soundtrack")] = "fighter jet sunset",
        [(1980, "Techno")] = "michigan central station",
        [(1980, "Video Game")] = "arcade joystick buttons",
        [(1980, "World")] = "flamenco guitar",
        // ── The 1990s ──
        [(1990, null)] = "floppy disks colorful",
        [(1990, "Blues")] = "cotton field road",
        [(1990, "Club")] = "blue laser beams",
        [(1990, "Country")] = "cowboy hats row",
        [(1990, "Electronic / Dance")] = "minidisc player",
        [(1990, "Folk")] = "rural mailbox",
        [(1990, "Hip-Hop / Rap")] = "boombox graffiti wall",
        [(1990, "House")] = "paris rooftops night",
        [(1990, "Indie")] = "four track cassette recorder",
        [(1990, "Jazz")] = "jazz club neon sign",
        [(1990, "Latin")] = "havana old car",
        [(1990, "Metal")] = "frozen forest dark",
        [(1990, "Musical")] = "comedy tragedy masks",
        [(1990, "Pop")] = "pink inflatable",
        [(1990, "Punk")] = "chain link fence graffiti",
        [(1990, "R&B")] = "rose petals candles",
        [(1990, "Rap")] = "lowrider car",
        [(1990, "Reggae")] = "red yellow green painted wood",
        [(1990, "Religious")] = "church organ pipes",
        [(1990, "Rock")] = "plaid flannel fabric",
        [(1990, "Soul")] = "warm candle room plants",
        [(1990, "Soundtrack")] = "ocean liner bow",
        [(1990, "Techno")] = "bank vault door",
        [(1990, "Video Game")] = "crt tv game console",
        [(1990, "World")] = "senegal market colors",
        // ── The 2000s ──
        [(2000, null)] = "flip phone y2k",
        [(2000, "Club")] = "superclub laser lights",
        [(2000, "Country")] = "dirt road sunset fence",
        [(2000, "Electronic / Dance")] = "white earbuds",
        [(2000, "Folk")] = "cabin in snowy woods",
        [(2000, "Hip-Hop / Rap")] = "chrome car rims",
        [(2000, "House")] = "ibiza sunset",
        [(2000, "Indie")] = "dive bar night",
        [(2000, "Jazz")] = "coffee shop piano",
        [(2000, "Latin")] = "san juan colorful street",
        [(2000, "Metal")] = "barbed wire dark",
        [(2000, "Musical")] = "school gym bleachers",
        [(2000, "Neo-Classical")] = "paris window rain",
        [(2000, "Pop")] = "y2k pink glitter",
        [(2000, "Punk")] = "checkered slip on shoes",
        [(2000, "R&B")] = "purple club lights",
        [(2000, "Rap")] = "gold chain jewelry",
        [(2000, "Reggae")] = "tropical beach bar",
        [(2000, "Religious")] = "concert haze light beams",
        [(2000, "Rock")] = "joshua tree desert",
        [(2000, "Soul")] = "incense smoke candles",
        [(2000, "Soundtrack")] = "misty mountains",
        [(2000, "Techno")] = "abandoned power plant",
        [(2000, "Trap")] = "atlanta skyline night",
        [(2000, "Video Game")] = "game controller dark",
        [(2000, "World")] = "sahara desert dunes",
        // ── The 2010s ──
        [(2010, null)] = "wireless earbuds case",
        [(2010, "Country")] = "pickup truck sunset",
        [(2010, "Electronic / Dance")] = "confetti falling dark",
        [(2010, "Folk")] = "mason jar lights",
        [(2010, "Funk")] = "gold sequins",
        [(2010, "Hip-Hop / Rap")] = "sneaker collection",
        [(2010, "House")] = "warehouse party lights",
        [(2010, "Indie")] = "bedroom fairy lights",
        [(2010, "Jazz")] = "los angeles palm trees",
        [(2010, "Latin")] = "neon palm tree",
        [(2010, "Metal")] = "skull candles",
        [(2010, "Musical")] = "quill and ink",
        [(2010, "Neo-Classical")] = "piano soft light",
        [(2010, "Pop")] = "headphones pastel",
        [(2010, "R&B")] = "toronto night skyline",
        [(2010, "Rap")] = "penthouse city night view",
        [(2010, "Rock")] = "guitar amp garage door",
        [(2010, "Soul")] = "vintage studio tape machine",
        [(2010, "Soundtrack")] = "ice crystals frost",
        [(2010, "Techno")] = "industrial tunnel lights",
        [(2010, "Trap")] = "purple smoke dark",
        [(2010, "Video Game")] = "rgb gaming setup",
        [(2010, "World")] = "lagos city",
    };

    /// <summary>
    /// What a mood asks for when there is no genre under it. These are the pooled list's own words, and the
    /// fallback for any pair that <see cref="Within"/> has no line for.
    ///
    /// <para>A genre added to <see cref="Metadata.Genres.All"/> later reads as its mood, not as
    /// nothing.</para>
    /// </summary>
    private static string? Mood(SmartPlaylistKind kind) => kind switch
    {
        SmartPlaylistKind.Calm => "calm sea",
        SmartPlaylistKind.Energetic => "storm",
        SmartPlaylistKind.Danceable => "club dance floor lights",
        SmartPlaylistKind.Focus => "still lake morning mist",
        SmartPlaylistKind.Sleep => "moonlight",

        // What the sound model hears. A scene each, as above, and never a face: a cover of a sad face is a
        // stranger's sadness on the listener's playlist.
        SmartPlaylistKind.Melancholy => "rain on window",
        SmartPlaylistKind.Happy => "sunflower field sunshine",
        SmartPlaylistKind.Angry => "fire flames dark",
        SmartPlaylistKind.Romantic => "candlelight table for two",
        SmartPlaylistKind.Zen => "zen garden stones",
        SmartPlaylistKind.NewYearsEve => "fireworks night sky",
        SmartPlaylistKind.Christmas => "christmas tree lights",

        // A decade always carries its own number, and never reaches this. Look answers the decade case
        // first. The line exists so that a kind with no words is a decision, not a gap.
        SmartPlaylistKind.Decade => "record shop interior",

        // The room the music is written for. Not a musician and not an instrument. Keys are the one thing
        // every classical record has, and a picture of an empty hall never shows a face.
        SmartPlaylistKind.Classical => "empty concert hall seats",
        _ => null,
    };

    /// <summary>
    /// What each mood-and-genre pair searches for.
    ///
    /// <para><b>Never the playlist's own name.</b> Every genre this app files under is also an ordinary
    /// English noun. Searching "Rock" returns geology, "Metal" returns armour, and "Folk", "House" and
    /// "Garage" are no better. So no line here uses its own genre's word, or either half of a slashed
    /// genre. The words describe the scene the pair suggests. The genre chose the scene. It is not what is
    /// searched for.</para>
    ///
    /// <para><b>Written out for each pair, because there is no formula.</b> A long table takes more typing
    /// than a rule. But no rule produces "juke joint dancing" from "Danceable" and "Blues". The table has
    /// the same shape, for the same reason, as the title table in <c>SmartPlaylistFace</c>. It is
    /// deliberately NOT that table. "Slow Burn" as a search returns photographs of fire.</para>
    ///
    /// <para><b>Concrete and visual, two or three words.</b> A vague query matches vaguely. An abstract
    /// one, such as "energy" or "warmth", matches nothing a person would recognise. Every line names
    /// something that can be photographed.</para>
    ///
    /// <para><b>Every line was run against the live index.</b> A query that reads well does not always
    /// match well. The only way to tell is to look at the results. For example, "moshpit crowd" returned a
    /// protest rally, and "juke joint dancing" returned a ballet mannequin. "outdoor soundsystem night"
    /// returned a studio mixing desk, and "megaphone crowd" returned nothing at all. Each line here was
    /// chosen by reading what the index returned.</para>
    ///
    /// <para><b>A pair whose music belongs to a decade asks for that decade.</b> "Northern Soul" is a
    /// mid-sixties scene, and "Swing Floor" is a nineteen-forties one. A photograph of a modern club under
    /// either name would not match its title, and the covers would mix eras. So the lines that CAN carry a
    /// period do, such as "1970s disco ball", "art deco theatre interior", "seven inch singles box" and
    /// "1990s rave warehouse". The lines that cannot carry a period do not. A fireplace, a still lake and a
    /// gathering storm belong to no decade. Adding one would narrow the search for nothing.</para>
    ///
    /// <para>The period goes in as a word the index actually holds, such as "1980s", "vintage", "retro" or
    /// "art deco". It is not a year, because that is how photographers tag pictures and how the search
    /// reads them. The genre's own era decides the period. The same mood over two genres gives two decades.
    /// That is why this is a table of pairs and not four searches.</para>
    ///
    /// <para><b>Lines must not ask for a PERSON.</b> A query for people returns faces, and the covers must
    /// not show faces. Such a query is refused by every answer it gets, and the cover falls back to a drawn
    /// figure. So the lines ask for the ROOM, the INSTRUMENT, the LIGHT or the silhouette. For example: a
    /// ballroom, not ballroom dancers. A stack of vinyl, not a dancefloor. A tambourine, not a choir. A
    /// picture of the place where a kind of music happens carries that music. It is also a picture this app
    /// is allowed to use.</para>
    ///
    /// <para><b>Each genre has its own line.</b> Without it, every genre row under one mood would run the
    /// same search. The rows could differ only by which of the same answers they landed on, and a chill
    /// hip-hop list could show a nineteenth-century British seascape.</para>
    ///
    /// <para>There is no line for <see cref="Metadata.Genres.Unknown"/>. It is the answer for a record that
    /// matched no other genre. The shelf never breaks it out, and no scene means "we could not
    /// tell".</para>
    /// </summary>
    private static readonly Dictionary<(SmartPlaylistKind Kind, string Genre), string> Within = new()
    {
        // ── Chill: the quiet end of each kind of music ──
        [(SmartPlaylistKind.Calm, "Rock")] = "embers dusk",
        [(SmartPlaylistKind.Calm, "Pop")] = "soft light window",
        [(SmartPlaylistKind.Calm, "Hip-Hop / Rap")] = "rain window night",
        [(SmartPlaylistKind.Calm, "Soul")] = "retro lounge interior lamp",
        [(SmartPlaylistKind.Calm, "Electronic / Dance")] = "drifting clouds",
        [(SmartPlaylistKind.Calm, "Jazz")] = "art deco bar interior",
        [(SmartPlaylistKind.Calm, "Blues")] = "railroad tracks dusk",
        [(SmartPlaylistKind.Calm, "Country")] = "wooden porch chairs",
        [(SmartPlaylistKind.Calm, "Folk")] = "fireplace hearth",
        [(SmartPlaylistKind.Calm, "Classical")] = "still lake dawn",
        [(SmartPlaylistKind.Calm, "Metal")] = "gathering clouds grey",
        [(SmartPlaylistKind.Calm, "Punk")] = "empty street dawn",
        [(SmartPlaylistKind.Calm, "Reggae")] = "palm shade beach",
        [(SmartPlaylistKind.Calm, "Latin")] = "vintage rio beach",
        [(SmartPlaylistKind.Calm, "World")] = "distant shore horizon",
        [(SmartPlaylistKind.Calm, "Religious")] = "stained glass light",
        [(SmartPlaylistKind.Calm, "Soundtrack")] = "empty cinema seats",
        [(SmartPlaylistKind.Calm, "Spoken Word")] = "book candlelight",
        [(SmartPlaylistKind.Calm, "Indie")] = "cassette tapes bedroom",
        [(SmartPlaylistKind.Calm, "Disco")] = "mirrorball reflections dim",
        [(SmartPlaylistKind.Calm, "Funk")] = "1970s wood panel den",
        [(SmartPlaylistKind.Calm, "R&B")] = "silk curtains lamplight",
        [(SmartPlaylistKind.Calm, "Rap")] = "subwoofer speaker dark",
        [(SmartPlaylistKind.Calm, "Trap")] = "empty parking lot night",
        [(SmartPlaylistKind.Calm, "Old School Hip Hop")] = "cassette tapes shelf",
        [(SmartPlaylistKind.Calm, "House")] = "sunrise city rooftop",
        [(SmartPlaylistKind.Calm, "Techno")] = "concrete corridor grey",
        [(SmartPlaylistKind.Calm, "Club")] = "neon sign wet pavement",
        [(SmartPlaylistKind.Calm, "Neo-Classical")] = "snow field bare tree",
        [(SmartPlaylistKind.Calm, "Opera")] = "velvet theatre curtain",
        [(SmartPlaylistKind.Calm, "Noise")] = "static screen grain",
        [(SmartPlaylistKind.Calm, "Avant-Garde")] = "white gallery wall",
        [(SmartPlaylistKind.Calm, "Video Game")] = "pixel sunset horizon",
        [(SmartPlaylistKind.Calm, "Musical")] = "empty stage single chair",

        // ── Adrenaline: the loud, busy end ──
        [(SmartPlaylistKind.Energetic, "Rock")] = "stage lights crowd",
        [(SmartPlaylistKind.Energetic, "Pop")] = "confetti stage",
        [(SmartPlaylistKind.Energetic, "Hip-Hop / Rap")] = "1980s graffiti subway train",
        [(SmartPlaylistKind.Energetic, "Soul")] = "spotlight microphone",
        [(SmartPlaylistKind.Energetic, "Electronic / Dance")] = "1990s rave warehouse",
        [(SmartPlaylistKind.Energetic, "Jazz")] = "vintage trumpet brass",
        [(SmartPlaylistKind.Energetic, "Blues")] = "vintage neon bar sign",
        [(SmartPlaylistKind.Energetic, "Country")] = "bonfire night",
        [(SmartPlaylistKind.Energetic, "Folk")] = "violin barn wooden",
        [(SmartPlaylistKind.Energetic, "Classical")] = "orchestra concert hall",
        [(SmartPlaylistKind.Energetic, "Metal")] = "lightning storm sky",
        [(SmartPlaylistKind.Energetic, "Punk")] = "torn posters wall",
        [(SmartPlaylistKind.Energetic, "Reggae")] = "outdoor concert speakers",
        [(SmartPlaylistKind.Energetic, "Latin")] = "flames fire",
        [(SmartPlaylistKind.Energetic, "World")] = "carnival float lights night",
        [(SmartPlaylistKind.Energetic, "Religious")] = "cathedral organ pipes light",
        [(SmartPlaylistKind.Energetic, "Soundtrack")] = "motion blur city night",
        [(SmartPlaylistKind.Energetic, "Spoken Word")] = "megaphone closeup",
        [(SmartPlaylistKind.Energetic, "Indie")] = "small venue lights",
        [(SmartPlaylistKind.Energetic, "Disco")] = "1970s mirrorball beams",
        [(SmartPlaylistKind.Energetic, "Funk")] = "brass section horns",
        [(SmartPlaylistKind.Energetic, "R&B")] = "silk stage drapes",
        [(SmartPlaylistKind.Energetic, "Rap")] = "concert stage lights microphone",
        [(SmartPlaylistKind.Energetic, "Trap")] = "bass speaker cone closeup",
        [(SmartPlaylistKind.Energetic, "Old School Hip Hop")] = "1980s spray cans wall",
        [(SmartPlaylistKind.Energetic, "House")] = "strobe lights ceiling",
        [(SmartPlaylistKind.Energetic, "Techno")] = "industrial hall lasers",
        [(SmartPlaylistKind.Energetic, "Club")] = "laser beams smoke",
        [(SmartPlaylistKind.Energetic, "Neo-Classical")] = "piano strings closeup",
        [(SmartPlaylistKind.Energetic, "Opera")] = "gilded balcony tiers",
        [(SmartPlaylistKind.Energetic, "Noise")] = "shattered glass shards",
        [(SmartPlaylistKind.Energetic, "Avant-Garde")] = "tangled wires sculpture",
        [(SmartPlaylistKind.Energetic, "Video Game")] = "arcade cabinet glow",
        [(SmartPlaylistKind.Energetic, "Musical")] = "footlights red curtain",

        // ── Dancefloor: busy over a level that holds still ──
        [(SmartPlaylistKind.Danceable, "Rock")] = "1970s disco ball",
        [(SmartPlaylistKind.Danceable, "Pop")] = "nightclub lights crowd",
        [(SmartPlaylistKind.Danceable, "Hip-Hop / Rap")] = "1980s boombox",
        [(SmartPlaylistKind.Danceable, "Soul")] = "seven inch singles box",
        [(SmartPlaylistKind.Danceable, "Electronic / Dance")] = "1990s rave lights",
        [(SmartPlaylistKind.Danceable, "Jazz")] = "art deco theatre interior",
        [(SmartPlaylistKind.Danceable, "Blues")] = "roadhouse bar interior night",
        [(SmartPlaylistKind.Danceable, "Country")] = "cowboy boots wooden floor",
        [(SmartPlaylistKind.Danceable, "Folk")] = "barn interior string lights",
        [(SmartPlaylistKind.Danceable, "Classical")] = "empty ballroom chandelier",
        [(SmartPlaylistKind.Danceable, "Metal")] = "concert crowd surge",
        [(SmartPlaylistKind.Danceable, "Punk")] = "sticker covered amplifier",
        [(SmartPlaylistKind.Danceable, "Reggae")] = "jamaican sound system speakers",
        [(SmartPlaylistKind.Danceable, "Latin")] = "tropical night street lights",
        [(SmartPlaylistKind.Danceable, "World")] = "festival lanterns night",
        [(SmartPlaylistKind.Danceable, "Religious")] = "tambourine closeup",
        [(SmartPlaylistKind.Danceable, "Soundtrack")] = "vintage film projector",
        [(SmartPlaylistKind.Danceable, "Spoken Word")] = "microphone stage",
        [(SmartPlaylistKind.Danceable, "Indie")] = "basement party lights",
        [(SmartPlaylistKind.Danceable, "Disco")] = "1970s glitter floor",
        [(SmartPlaylistKind.Danceable, "Funk")] = "1970s dance floor squares",
        [(SmartPlaylistKind.Danceable, "R&B")] = "smoke lounge low light",
        [(SmartPlaylistKind.Danceable, "Rap")] = "1990s turntable closeup",
        [(SmartPlaylistKind.Danceable, "Trap")] = "subwoofer stack dark",
        [(SmartPlaylistKind.Danceable, "Old School Hip Hop")] = "1980s turntables mixer",
        [(SmartPlaylistKind.Danceable, "House")] = "1990s dance floor smoke",
        [(SmartPlaylistKind.Danceable, "Techno")] = "strobe tunnel dark",
        [(SmartPlaylistKind.Danceable, "Club")] = "velvet rope entrance",
        [(SmartPlaylistKind.Danceable, "Neo-Classical")] = "marble hall reflections",
        [(SmartPlaylistKind.Danceable, "Opera")] = "grand foyer staircase",
        [(SmartPlaylistKind.Danceable, "Noise")] = "amplifier stack wall",
        [(SmartPlaylistKind.Danceable, "Avant-Garde")] = "geometric floor pattern",
        [(SmartPlaylistKind.Danceable, "Video Game")] = "neon grid horizon",
        [(SmartPlaylistKind.Danceable, "Musical")] = "tap shoes wooden stage",

        // ── Focus: the same still level with little happening over it ──
        //
        // These lines describe where you would be, not what the record does. The names lean the same
        // way: the hour, the room, the window. A genre with no line here uses the mood's own words.
        [(SmartPlaylistKind.Focus, "Rock")] = "golden hour sunlight window",
        [(SmartPlaylistKind.Focus, "Pop")] = "hotel lounge armchair soft light",
        [(SmartPlaylistKind.Focus, "Funk")] = "turntable vinyl warm light",
        [(SmartPlaylistKind.Focus, "Soul")] = "city window night blue",
        [(SmartPlaylistKind.Focus, "Hip-Hop / Rap")] = "city rooftop skyline dusk",
        [(SmartPlaylistKind.Focus, "Electronic / Dance")] = "office desk window daylight",
        [(SmartPlaylistKind.Focus, "Jazz")] = "piano bar interior dim light",
        [(SmartPlaylistKind.Focus, "Folk")] = "forest path morning light",

        // Lights out has no genre rows at all. It is the one mood cut absolutely rather than within a genre
        // (see SmartPlaylists.BrokenOutByGenre), so "sleep jazz" is never asked. Nothing here answers it,
        // and it uses the mood's own words. Zen and New Year's Eve have no genre rows either.

        // ── Melancholy: rain, grey light and empty places ──
        [(SmartPlaylistKind.Melancholy, "Rock")] = "grey sky empty road",
        [(SmartPlaylistKind.Melancholy, "Indie")] = "unmade bed window light",
        [(SmartPlaylistKind.Melancholy, "Pop")] = "wilted roses",
        [(SmartPlaylistKind.Melancholy, "Soul")] = "rain puddle reflections street",
        [(SmartPlaylistKind.Melancholy, "R&B")] = "street lamp night fog",
        [(SmartPlaylistKind.Melancholy, "Hip-Hop / Rap")] = "rainy car window night",
        [(SmartPlaylistKind.Melancholy, "Electronic / Dance")] = "neon reflections rain",
        [(SmartPlaylistKind.Melancholy, "Jazz")] = "empty cafe night window",
        [(SmartPlaylistKind.Melancholy, "Folk")] = "misty moor stone wall",
        [(SmartPlaylistKind.Melancholy, "Classical")] = "cathedral candles dark",
        [(SmartPlaylistKind.Melancholy, "Metal")] = "dark forest fog",
        [(SmartPlaylistKind.Melancholy, "Latin")] = "empty harbour boats dusk",
        [(SmartPlaylistKind.Melancholy, "Soundtrack")] = "empty pier sunset",

        // ── Feel Good: sun, colour and a day out ──
        [(SmartPlaylistKind.Happy, "Rock")] = "electric guitar sunlight",
        [(SmartPlaylistKind.Happy, "Indie")] = "fried egg breakfast sunlight",
        [(SmartPlaylistKind.Happy, "Pop")] = "colorful candy",
        [(SmartPlaylistKind.Happy, "Disco")] = "1970s roller skates",
        [(SmartPlaylistKind.Happy, "Funk")] = "1970s retro living room",
        [(SmartPlaylistKind.Happy, "Soul")] = "vintage radio sunlight",
        [(SmartPlaylistKind.Happy, "R&B")] = "golden hour city",
        [(SmartPlaylistKind.Happy, "Hip-Hop / Rap")] = "convertible car open road",
        [(SmartPlaylistKind.Happy, "House")] = "colorful balloons sky",
        [(SmartPlaylistKind.Happy, "Electronic / Dance")] = "colorful smoke",
        [(SmartPlaylistKind.Happy, "Jazz")] = "vintage saxophone",
        [(SmartPlaylistKind.Happy, "Folk")] = "picnic basket meadow",
        [(SmartPlaylistKind.Happy, "Latin")] = "papel picado",
        [(SmartPlaylistKind.Happy, "Soundtrack")] = "hot air balloons sunrise",

        // ── Rage: fire, red light and things that break ──
        [(SmartPlaylistKind.Angry, "Rock")] = "red smoke dark",
        [(SmartPlaylistKind.Angry, "Indie")] = "burning paper",
        [(SmartPlaylistKind.Angry, "Pop")] = "burning match closeup",
        [(SmartPlaylistKind.Angry, "Hip-Hop / Rap")] = "boxing gloves dark",
        [(SmartPlaylistKind.Angry, "House")] = "pyrotechnics sparks burst",
        [(SmartPlaylistKind.Angry, "Electronic / Dance")] = "red laser lights dark",
        [(SmartPlaylistKind.Angry, "Metal")] = "smashed guitar",
        [(SmartPlaylistKind.Angry, "Club")] = "red strobe lights smoke",

        // ── Date Night: candles, flowers and warm low light ──
        [(SmartPlaylistKind.Romantic, "Rock")] = "lighter flame dark",
        [(SmartPlaylistKind.Romantic, "Indie")] = "old books roses",
        [(SmartPlaylistKind.Romantic, "Pop")] = "pink heart balloons",
        [(SmartPlaylistKind.Romantic, "Disco")] = "mirrorball pink light",
        [(SmartPlaylistKind.Romantic, "Funk")] = "vintage red velvet sofa",
        [(SmartPlaylistKind.Romantic, "Soul")] = "candle rain window",
        [(SmartPlaylistKind.Romantic, "R&B")] = "candles dark room",
        [(SmartPlaylistKind.Romantic, "Hip-Hop / Rap")] = "handwritten letter roses",
        [(SmartPlaylistKind.Romantic, "House")] = "rooftop string lights dusk",
        [(SmartPlaylistKind.Romantic, "Electronic / Dance")] = "neon heart sign",
        [(SmartPlaylistKind.Romantic, "Jazz")] = "wine glasses dim bar",
        [(SmartPlaylistKind.Romantic, "Folk")] = "wildflower bouquet wooden table",
        [(SmartPlaylistKind.Romantic, "Latin")] = "spanish guitar red rose",

        // ── Focus: the same still level, a place to think in (the rows added 2026-12-01, so that every row has a photograph) ──
        [(SmartPlaylistKind.Focus, "Avant-Garde")] = "abstract shadows concrete",
        [(SmartPlaylistKind.Focus, "Blues")] = "harmonica on wooden table",
        [(SmartPlaylistKind.Focus, "Club")] = "empty bar stools morning",
        [(SmartPlaylistKind.Focus, "Country")] = "barn window morning light",
        [(SmartPlaylistKind.Focus, "Musical")] = "script pages stage light",
        [(SmartPlaylistKind.Focus, "Neo-Classical")] = "grand piano empty room",
        [(SmartPlaylistKind.Focus, "Noise")] = "radio dials close up",
        [(SmartPlaylistKind.Focus, "Old School Hip Hop")] = "boombox on brick wall",
        [(SmartPlaylistKind.Focus, "Opera")] = "theatre balcony empty",
        [(SmartPlaylistKind.Focus, "Punk")] = "photocopied flyers wall",
        [(SmartPlaylistKind.Focus, "Reggae")] = "hammock palm shade",
        [(SmartPlaylistKind.Focus, "Religious")] = "candles quiet chapel",
        [(SmartPlaylistKind.Focus, "Spoken Word")] = "typewriter and notebook",
        [(SmartPlaylistKind.Focus, "Techno")] = "server room blue lights",
        [(SmartPlaylistKind.Focus, "Trap")] = "night highway light trails",
        [(SmartPlaylistKind.Focus, "Video Game")] = "pixel art screen glow",
        [(SmartPlaylistKind.Focus, "World")] = "map and compass desk",

        // ── Melancholy: rain, grey, the end of something (the rows added 2026-12-01, so that every row has a photograph) ──
        [(SmartPlaylistKind.Melancholy, "Avant-Garde")] = "foggy empty gallery",
        [(SmartPlaylistKind.Melancholy, "Blues")] = "rain on train window",
        [(SmartPlaylistKind.Melancholy, "Club")] = "neon sign switched off",
        [(SmartPlaylistKind.Melancholy, "Country")] = "abandoned farmhouse fog",
        [(SmartPlaylistKind.Melancholy, "Disco")] = "mirrorball grey empty room",
        [(SmartPlaylistKind.Melancholy, "Funk")] = "faded vinyl sleeves rain",
        [(SmartPlaylistKind.Melancholy, "House")] = "after party empty room dawn",
        [(SmartPlaylistKind.Melancholy, "Musical")] = "dark stage single spotlight",
        [(SmartPlaylistKind.Melancholy, "Neo-Classical")] = "dusty piano keys",
        [(SmartPlaylistKind.Melancholy, "Noise")] = "broken television static",
        [(SmartPlaylistKind.Melancholy, "Old School Hip Hop")] = "rainy brick alley",
        [(SmartPlaylistKind.Melancholy, "Opera")] = "wilted roses on stage",
        [(SmartPlaylistKind.Melancholy, "Punk")] = "torn posters rain",
        [(SmartPlaylistKind.Melancholy, "Rap")] = "grey city rooftop rain",
        [(SmartPlaylistKind.Melancholy, "Reggae")] = "storm over beach palms",
        [(SmartPlaylistKind.Melancholy, "Religious")] = "church window rain",
        [(SmartPlaylistKind.Melancholy, "Spoken Word")] = "old letters rain",
        [(SmartPlaylistKind.Melancholy, "Techno")] = "grey concrete fog",
        [(SmartPlaylistKind.Melancholy, "Trap")] = "streetlight rain puddle",
        [(SmartPlaylistKind.Melancholy, "Video Game")] = "abandoned arcade machines",
        [(SmartPlaylistKind.Melancholy, "World")] = "foggy mountain village",

        // ── Feel Good: sunshine, colour and open air (the rows added 2026-12-01, so that every row has a photograph) ──
        [(SmartPlaylistKind.Happy, "Avant-Garde")] = "rainbow abstract shapes",
        [(SmartPlaylistKind.Happy, "Blues")] = "sunny front porch guitar",
        [(SmartPlaylistKind.Happy, "Classical")] = "spring blossom garden",
        [(SmartPlaylistKind.Happy, "Club")] = "confetti party lights",
        [(SmartPlaylistKind.Happy, "Country")] = "sunflowers pickup truck",
        [(SmartPlaylistKind.Happy, "Metal")] = "festival flags sunshine",
        [(SmartPlaylistKind.Happy, "Musical")] = "theatre marquee lights",
        [(SmartPlaylistKind.Happy, "Neo-Classical")] = "sunlit piano room",
        [(SmartPlaylistKind.Happy, "Noise")] = "colorful paint splash",
        [(SmartPlaylistKind.Happy, "Old School Hip Hop")] = "colorful graffiti sunny wall",
        [(SmartPlaylistKind.Happy, "Opera")] = "golden theatre chandelier",
        [(SmartPlaylistKind.Happy, "Punk")] = "skateboard deck sunshine",
        [(SmartPlaylistKind.Happy, "Rap")] = "sunny basketball court",
        [(SmartPlaylistKind.Happy, "Reggae")] = "tropical beach sunshine",
        [(SmartPlaylistKind.Happy, "Religious")] = "sunbeams through trees",
        [(SmartPlaylistKind.Happy, "Spoken Word")] = "sunny cafe table book",
        [(SmartPlaylistKind.Happy, "Techno")] = "colorful laser lights",
        [(SmartPlaylistKind.Happy, "Trap")] = "neon palm sunset",
        [(SmartPlaylistKind.Happy, "Video Game")] = "retro arcade colorful lights",
        [(SmartPlaylistKind.Happy, "World")] = "colorful market spices",

        // ── Rage: fire, storm, red and black (the rows added 2026-12-01, so that every row has a photograph) ──
        [(SmartPlaylistKind.Angry, "Avant-Garde")] = "torn paper black red",
        [(SmartPlaylistKind.Angry, "Blues")] = "broken guitar string",
        [(SmartPlaylistKind.Angry, "Classical")] = "thunderstorm over sea",
        [(SmartPlaylistKind.Angry, "Country")] = "dust storm prairie",
        [(SmartPlaylistKind.Angry, "Folk")] = "axe chopping wood",
        [(SmartPlaylistKind.Angry, "Jazz")] = "trumpet red light dark",
        [(SmartPlaylistKind.Angry, "Latin")] = "red chili fire",
        [(SmartPlaylistKind.Angry, "Neo-Classical")] = "dark piano storm",
        [(SmartPlaylistKind.Angry, "Noise")] = "shattered glass dark",
        [(SmartPlaylistKind.Angry, "Old School Hip Hop")] = "spray paint cans night",
        [(SmartPlaylistKind.Angry, "Opera")] = "dramatic red stage curtain",
        [(SmartPlaylistKind.Angry, "Punk")] = "metal studs black leather closeup",
        [(SmartPlaylistKind.Angry, "Rap")] = "chain link fence red light",
        [(SmartPlaylistKind.Angry, "Reggae")] = "sugar cane fire smoke",
        [(SmartPlaylistKind.Angry, "Religious")] = "lightning over cathedral",
        [(SmartPlaylistKind.Angry, "Spoken Word")] = "crumpled paper fire",
        [(SmartPlaylistKind.Angry, "Techno")] = "industrial machine sparks",
        [(SmartPlaylistKind.Angry, "Trap")] = "red haze dark alley",
        [(SmartPlaylistKind.Angry, "Video Game")] = "glitch screen red",
        [(SmartPlaylistKind.Angry, "World")] = "volcano eruption",

        // ── Date Night: candles, flowers and warm low light (the rows added 2026-12-01, so that every row has a photograph) ──
        [(SmartPlaylistKind.Romantic, "Avant-Garde")] = "abstract heart painting",
        [(SmartPlaylistKind.Romantic, "Blues")] = "whiskey glasses candle",
        [(SmartPlaylistKind.Romantic, "Classical")] = "violin and roses",
        [(SmartPlaylistKind.Romantic, "Country")] = "picnic blanket sunset field",
        [(SmartPlaylistKind.Romantic, "Metal")] = "black roses candles",
        [(SmartPlaylistKind.Romantic, "Musical")] = "theatre tickets roses",
        [(SmartPlaylistKind.Romantic, "Neo-Classical")] = "rose petals piano",
        [(SmartPlaylistKind.Romantic, "Noise")] = "tangled fairy lights",
        [(SmartPlaylistKind.Romantic, "Old School Hip Hop")] = "cassette mixtape heart",
        [(SmartPlaylistKind.Romantic, "Opera")] = "red roses theatre box",
        [(SmartPlaylistKind.Romantic, "Punk")] = "heart graffiti brick wall",
        [(SmartPlaylistKind.Romantic, "Rap")] = "red roses city night",
        [(SmartPlaylistKind.Romantic, "Reggae")] = "beach sunset two chairs",
        [(SmartPlaylistKind.Romantic, "Religious")] = "wedding chapel flowers",
        [(SmartPlaylistKind.Romantic, "Soundtrack")] = "cinema tickets popcorn",
        [(SmartPlaylistKind.Romantic, "Spoken Word")] = "love letters ribbon",
        [(SmartPlaylistKind.Romantic, "Techno")] = "pink fog lights",
        [(SmartPlaylistKind.Romantic, "Trap")] = "pink neon city night",
        [(SmartPlaylistKind.Romantic, "Video Game")] = "pixel heart screen",
        [(SmartPlaylistKind.Romantic, "World")] = "paper lanterns night",
        //
        // Every row a mood can break out to has a line now, and a photograph in scripts/playlist-photos.json
        // (PlaylistPhotoTests.Every_mood_list_has_a_photograph). A genre added later asks for its mood's own
        // words until it is given a line and a picture.
    };
}
