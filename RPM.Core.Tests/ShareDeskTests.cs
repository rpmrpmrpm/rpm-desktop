using RPM.Core.Sharing;

namespace RPM.Core.Tests;

/// <summary>
/// The lane that cloud grants and revocations go through. "Stop sharing" removes the computer from the book and
/// writes the revocation it owes. A grant decided before that, from an older copy of the book, must not undo it:
/// either the grant finishes first and the revocation follows, or the grant finds the computer gone at its turn.
/// </summary>
public class ShareDeskTests
{
    private const string Me = "acct-me";
    private const string Friend = "acct-friend";
    private const string Other = "acct-other";

    private static TrustedPeer FriendsPc(string deviceId = "pc") => new()
    {
        DeviceId = deviceId,
        PublicKey = System.Text.Encoding.UTF8.GetBytes(deviceId),
        Name = "Friend's PC",
        Kind = PeerKind.Guest,
        AccountUserId = Friend,
        AccountProvedUtcTicks = 1,
        PairedAs = new PairedAccounts { Mine = Me, Theirs = Friend },
    };

    private static readonly CloudGrant ToFriend = new(Friend, "Friend's PC");

    /// <summary>A book, an owed list and a cloud, all in memory. <see cref="Calls"/> records what reached the
    /// cloud, in order. A grant or revocation waits for its gate when one is set.</summary>
    private sealed class World
    {
        public List<TrustedPeer> Peers { get; } = [];
        public List<OwedRevocation> Owed { get; } = [];
        public List<string> Calls { get; } = [];
        public string Account { get; set; } = Me;
        public TaskCompletionSource? GrantGate { get; set; }
        public TaskCompletionSource? RevokeGate { get; set; }
        public Exception? RevokeFails { get; set; }

        public ShareDesk Desk() => new(
            async (grant, _) =>
            {
                Calls.Add("grant " + grant.GranteeId);
                if (GrantGate is { } gate)
                    await gate.Task;
                return true;
            },
            async (theirs, _) =>
            {
                if (RevokeGate is { } gate)
                    await gate.Task;
                if (RevokeFails is { } failure)
                    throw failure;
                Calls.Add("revoke " + theirs);
            },
            () => [.. Peers],
            () => [.. Owed],
            one => Owed.Remove(one),
            () => Account);

        /// <summary>What <c>SharingService.Forget</c> does: out of the book first, then the revocation.</summary>
        public void StopSharing(string deviceId)
        {
            var removed = Peers.Single(p => p.DeviceId == deviceId);
            Peers.Remove(removed);
            if (PeerTrust.RevocationFor(removed, Account) is { } owed)
                Owed.Add(owed);
        }
    }

    [Fact]
    public async Task A_grant_already_on_its_way_finishes_before_the_revocation_is_sent()
    {
        var world = new World { GrantGate = new() };
        world.Peers.Add(FriendsPc());
        var desk = world.Desk();

        var granting = desk.GrantAsync("pc", ToFriend, CancellationToken.None);
        world.StopSharing("pc");
        var settling = desk.SettleAsync(CancellationToken.None);

        Assert.False(settling.IsCompleted);
        world.GrantGate.SetResult();
        await granting;
        await settling;

        Assert.Equal(["grant " + Friend, "revoke " + Friend], world.Calls);
        Assert.Empty(world.Owed);
    }

    [Fact]
    public async Task A_grant_that_gets_its_turn_after_stop_sharing_is_not_sent()
    {
        // A revocation holds the lane, so the grant waits behind it. Stop sharing happens while it waits.
        var world = new World { RevokeGate = new() };
        world.Peers.Add(FriendsPc());
        world.Owed.Add(new OwedRevocation(Me, Other));
        var desk = world.Desk();

        var settling = desk.SettleAsync(CancellationToken.None);
        var granting = desk.GrantAsync("pc", ToFriend, CancellationToken.None);
        world.StopSharing("pc");
        world.RevokeGate.SetResult();
        await settling;

        Assert.Null(await granting);
        Assert.DoesNotContain("grant " + Friend, world.Calls);
    }

    [Fact]
    public async Task A_grant_for_a_computer_still_in_the_book_is_sent()
    {
        var world = new World();
        world.Peers.Add(FriendsPc());

        Assert.True(await world.Desk().GrantAsync("pc", ToFriend, CancellationToken.None));
        Assert.Equal(["grant " + Friend], world.Calls);
    }

    [Fact]
    public async Task A_revocation_that_fails_stays_owed_for_the_next_round()
    {
        var world = new World { RevokeFails = new HttpRequestException("offline") };
        world.Peers.Add(FriendsPc());
        world.StopSharing("pc");
        var desk = world.Desk();

        await Assert.ThrowsAsync<HttpRequestException>(() => desk.SettleAsync(CancellationToken.None));
        Assert.Equal([new OwedRevocation(Me, Friend)], world.Owed);

        world.RevokeFails = null;
        Assert.Equal(1, await desk.SettleAsync(CancellationToken.None));
        Assert.Empty(world.Owed);
    }

    [Fact]
    public async Task A_revocation_waits_while_another_account_is_signed_in()
    {
        var world = new World();
        world.Peers.Add(FriendsPc());
        world.StopSharing("pc");
        world.Account = Other;

        Assert.Equal(0, await world.Desk().SettleAsync(CancellationToken.None));
        Assert.Empty(world.Calls);
        Assert.Equal([new OwedRevocation(Me, Friend)], world.Owed);
    }

    [Fact]
    public async Task A_revocation_is_dropped_while_the_friends_other_computer_is_still_paired()
    {
        var world = new World();
        world.Peers.Add(FriendsPc("pc"));
        world.Peers.Add(FriendsPc("laptop"));
        world.StopSharing("pc");

        Assert.Equal(0, await world.Desk().SettleAsync(CancellationToken.None));
        Assert.Empty(world.Calls);
        Assert.Empty(world.Owed);
    }

    [Fact]
    public async Task Pairing_again_before_the_revocation_is_sent_keeps_the_share()
    {
        var world = new World();
        world.Peers.Add(FriendsPc());
        world.StopSharing("pc");
        world.Peers.Add(FriendsPc());
        var desk = world.Desk();

        Assert.Equal(0, await desk.SettleAsync(CancellationToken.None));
        Assert.True(await desk.GrantAsync("pc", ToFriend, CancellationToken.None));
        Assert.Equal(["grant " + Friend], world.Calls);
    }
}
