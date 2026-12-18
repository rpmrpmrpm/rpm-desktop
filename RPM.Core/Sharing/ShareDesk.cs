namespace RPM.Core.Sharing;

/// <summary>
/// The one way to make or take back a cloud share. Grants and revocations go through one lane, one at a time, and
/// each one decides at its turn, from the book as it is then.
///
/// <para>This order is what makes "Stop sharing" hold. A grant is decided from a copy of the book taken at the
/// start of a round, or at pairing, and is sent seconds later. Without the lane, a computer removed in between
/// would be granted again after its share was taken back. With it, a grant that was already on its way finishes
/// first and the revocation comes after it. A grant that gets its turn after the removal finds the peer gone and
/// is not sent. This holds only if the computer is removed from the book before its revocation is written.</para>
/// </summary>
/// <param name="grant">Makes a share. False when the collection already reaches its limit.</param>
/// <param name="revoke">Takes back the share made for an account. Throws when the request fails.</param>
/// <param name="peers">The book as it is now.</param>
/// <param name="owed">The revocations still owed, as they are now.</param>
/// <param name="settled">Takes one off the owed list: it was sent, or it is no longer wanted.</param>
/// <param name="myAccount">The account signed in now, or an empty string.</param>
public sealed class ShareDesk(
    Func<CloudGrant, CancellationToken, Task<bool>> grant,
    Func<string, CancellationToken, Task> revoke,
    Func<IReadOnlyList<TrustedPeer>> peers,
    Func<IReadOnlyList<OwedRevocation>> owed,
    Action<OwedRevocation> settled,
    Func<string> myAccount)
{
    private readonly SemaphoreSlim _lane = new(1, 1);

    /// <summary>Grants <paramref name="share"/> if <paramref name="deviceId"/> is still in the book at its turn.
    /// True when granted, false when the collection already reaches its limit, null when the peer has left the
    /// book.</summary>
    public async Task<bool?> GrantAsync(string deviceId, CloudGrant share, CancellationToken cancellation)
    {
        await _lane.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (PeerTrust.Find(peers(), deviceId) is null)
                return null;
            return await grant(share, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _lane.Release();
        }
    }

    /// <summary>Sends, keeps or drops each owed revocation (see <see cref="PeerTrust.NextStep"/>). Returns how
    /// many were sent. A request that fails throws, and that revocation and the ones after it stay owed.</summary>
    public async Task<int> SettleAsync(CancellationToken cancellation)
    {
        await _lane.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var sent = 0;
            foreach (var one in owed())
            {
                switch (PeerTrust.NextStep(one, myAccount(), peers()))
                {
                    case RevocationStep.Drop:
                        settled(one);
                        break;

                    case RevocationStep.Send:
                        // The server answers a share that is not there with success too, so sending one twice
                        // is safe.
                        await revoke(one.Theirs, cancellation).ConfigureAwait(false);
                        settled(one);
                        sent++;
                        break;

                    case RevocationStep.Wait:
                        break;
                }
            }
            return sent;
        }
        finally
        {
            _lane.Release();
        }
    }
}
