using RPM.Core.Sharing;

namespace RPM.Core.Tests;

/// <summary>
/// Which cloud share has to be taken back when a computer is removed from the book, and when it is sent.
///
/// <para>A pairing grants the friend's account this account's cloud copies. Removing the computer must take that
/// grant back, or the friend's phone keeps the collection and their computer keeps playing its cloud copies after
/// "Stop sharing". These tests pin who is owed a revocation, and that another pairing with the same friend keeps
/// the share.</para>
/// </summary>
public class ShareRevocationTests
{
    private const string Me = "acct-me";
    private const string Friend = "acct-friend";
    private const string Other = "acct-other";

    private static TrustedPeer Peer(
        string deviceId, PairedAccounts? pairedAs, string account = "", PeerKind kind = PeerKind.Guest) => new()
    {
        DeviceId = deviceId,
        PublicKey = System.Text.Encoding.UTF8.GetBytes(deviceId),
        Name = "Friend's PC",
        Kind = kind,
        AccountUserId = account,
        AccountProvedUtcTicks = account.Length > 0 ? 1 : 0,
        PairedAs = pairedAs,
    };

    private static TrustedPeer FriendsPc(string deviceId = "pc") =>
        Peer(deviceId, new PairedAccounts { Mine = Me, Theirs = Friend }, Friend);

    [Fact]
    public void A_removed_guest_owes_a_revocation_between_the_paired_accounts()
    {
        var owed = PeerTrust.RevocationFor(FriendsPc(), Me);

        Assert.Equal(new OwedRevocation(Me, Friend), owed);
    }

    [Fact]
    public void The_paired_accounts_decide_even_when_another_account_is_signed_in_here()
    {
        // The grant was made by the account the pairing was made under, so that is the one that takes it back.
        Assert.Equal(new OwedRevocation(Me, Friend), PeerTrust.RevocationFor(FriendsPc(), Other));
    }

    [Fact]
    public void A_removed_computer_of_your_own_owes_nothing()
    {
        var own = Peer("laptop", new PairedAccounts { Mine = Me, Theirs = Me }, Me, PeerKind.Account);

        Assert.Null(PeerTrust.RevocationFor(own, Me));
    }

    [Fact]
    public void A_guest_paired_before_the_accounts_were_recorded_owes_one_from_the_account_here()
    {
        // Such a pairing may hold a share made by whichever account was signed in. Taking back the share of the
        // account signed in now is what "Stop sharing" asks for. If another pairing still needs it, that pairing's
        // computer grants it again on its next round.
        var old = Peer("pc", pairedAs: null, Friend);

        Assert.Equal(new OwedRevocation(Me, Friend), PeerTrust.RevocationFor(old, Me));
    }

    [Fact]
    public void A_guest_whose_account_was_never_proved_owes_nothing()
    {
        // No account was proved, so no share was ever made for it.
        Assert.Null(PeerTrust.RevocationFor(Peer("pc", new PairedAccounts { Mine = Me }), Me));
        Assert.Null(PeerTrust.RevocationFor(Peer("pc", pairedAs: null), Me));
    }

    [Fact]
    public void A_guest_paired_while_signed_out_here_owes_nothing()
    {
        Assert.Null(PeerTrust.RevocationFor(Peer("pc", new PairedAccounts { Mine = "", Theirs = Friend }, Friend), ""));
    }

    [Fact]
    public void A_revocation_is_sent_by_the_account_that_made_the_share()
    {
        var step = PeerTrust.NextStep(new OwedRevocation(Me, Friend), Me, peers: []);

        Assert.Equal(RevocationStep.Send, step);
    }

    [Fact]
    public void A_revocation_waits_while_another_account_or_nobody_is_signed_in()
    {
        // The request carries the token of whoever is signed in. Sent now, it would take back that account's
        // share instead.
        Assert.Equal(RevocationStep.Wait, PeerTrust.NextStep(new OwedRevocation(Me, Friend), Other, peers: []));
        Assert.Equal(RevocationStep.Wait, PeerTrust.NextStep(new OwedRevocation(Me, Friend), "", peers: []));
    }

    [Fact]
    public void A_revocation_is_dropped_while_another_pairing_with_that_friend_is_in_the_book()
    {
        // The friend's second computer is paired between the same two accounts. The share is still wanted.
        var step = PeerTrust.NextStep(new OwedRevocation(Me, Friend), Me, peers: [FriendsPc("laptop")]);

        Assert.Equal(RevocationStep.Drop, step);
    }

    [Fact]
    public void A_pairing_with_somebody_else_does_not_keep_the_share()
    {
        var someoneElse = Peer("mac", new PairedAccounts { Mine = Me, Theirs = Other }, Other);

        var step = PeerTrust.NextStep(new OwedRevocation(Me, Friend), Me, peers: [someoneElse]);

        Assert.Equal(RevocationStep.Send, step);
    }

    [Fact]
    public void Pairing_again_with_the_same_friend_drops_the_revocation()
    {
        // Stop sharing, then a new code typed before the revocation went out. The new pairing wants the share.
        var again = FriendsPc("pc");

        Assert.Equal(RevocationStep.Drop, PeerTrust.NextStep(new OwedRevocation(Me, Friend), Me, peers: [again]));
    }
}
