using RPM.Desktop.Presentation.Pegasus;
using Xunit;

namespace RPM.Desktop.Tests;

/// <summary>
/// The faces the Pegasus screens keep by act. A face read from a partial answer must never be kept once the
/// act has been chosen again from the whole answer, in whichever order the re-choice and the read arrive.
/// </summary>
public class ArtistFaceStoreTests
{
    /// <summary>The act was chosen again while the read ran: what it read is the partial picture, and it is not
    /// kept.</summary>
    [Fact]
    public void A_face_read_before_the_act_was_chosen_again_is_not_kept()
    {
        var store = new ArtistFaceStore(10);
        var ask = store.Start("Talk Talk");

        store.Rechosen("Talk Talk");
        store.Keep(ask, [1]);

        Assert.False(store.Current(ask));
        Assert.False(store.TryGet("Talk Talk", out _));
    }

    /// <summary>A read started after the act was chosen again is current, and its face is kept.</summary>
    [Fact]
    public void A_face_read_after_the_act_was_chosen_again_is_kept()
    {
        var store = new ArtistFaceStore(10);
        store.Rechosen("Talk Talk");

        var ask = store.Start("talk talk");
        store.Keep(ask, [2]);

        Assert.True(store.TryGet("Talk Talk", out var bytes));
        Assert.Equal([2], bytes);
    }

    /// <summary>Choosing the act again drops the face kept for it, so the next visit reads it again. Other acts
    /// keep theirs.</summary>
    [Fact]
    public void Choosing_an_act_again_drops_only_its_own_face()
    {
        var store = new ArtistFaceStore(10);
        store.Keep(store.Start("Talk Talk"), [1]);
        store.Keep(store.Start("Portishead"), [3]);

        store.Rechosen("Talk Talk");

        Assert.False(store.TryGet("Talk Talk", out _));
        Assert.True(store.TryGet("Portishead", out _));
    }

    /// <summary>"No photograph" is kept as an answer too.</summary>
    [Fact]
    public void No_photograph_is_kept_as_an_answer()
    {
        var store = new ArtistFaceStore(10);
        store.Keep(store.Start("Nobody"), null);

        Assert.True(store.TryGet("Nobody", out var bytes));
        Assert.Null(bytes);
    }
}
