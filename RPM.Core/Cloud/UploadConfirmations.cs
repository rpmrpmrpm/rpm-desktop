using System.Net;
using RPM.Core.Net;
using RPM.Core.Threading;

namespace RPM.Core.Cloud;

/// <summary>
/// Confirms uploads, one request at a time. Tracks that finish while a request is under way go together in
/// the next one.
///
/// <para>The service adds the tracks of an account one after another, so more requests at once would only
/// wait for each other. One request for several tracks also saves the round trips, which is most of the time
/// a small file takes.</para>
///
/// <para>One instance for each run, with the run's token. Safe to use from several threads.</para>
/// </summary>
/// <param name="send">Sends one request (<see cref="RpmCloudClient.ConfirmUploadsAsync"/>).</param>
/// <param name="clock">The clock the waits between two tries go by.</param>
/// <param name="run">The run's token. A track whose confirmation is cut off by it is confirmed again by the
/// next run, and the account is not charged twice for it.</param>
public sealed class UploadConfirmations(
    Func<IReadOnlyList<SentUpload>, CancellationToken, Task<ConfirmedUploads>> send,
    TimeProvider clock,
    CancellationToken run)
{
    /// <summary>How often a request is sent before its tracks count as failed.</summary>
    internal const int Tries = 4;

    private readonly Lock _gate = new();
    private readonly List<(SentUpload Upload, TaskCompletionSource<CloudQuota> Answer)> _waiting = [];
    private bool _sending;

    /// <summary>
    /// Confirms one upload, together with others that wait. Returns when the track is in the account, with
    /// the account's usage.
    /// </summary>
    /// <exception cref="CloudQuotaExceededException">The account has no room for the track.</exception>
    /// <exception cref="CloudRejectedException">The service refused this track. The others of the same
    /// request are not affected.</exception>
    public Task<CloudQuota> ConfirmAsync(SentUpload upload)
    {
        ArgumentNullException.ThrowIfNull(upload);

        var answer = new TaskCompletionSource<CloudQuota>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _waiting.Add((upload, answer));
            if (_sending)
                return answer.Task;
            _sending = true;
        }

        _ = SendWaitingAsync();
        return answer.Task;
    }

    private async Task SendWaitingAsync()
    {
        while (true)
        {
            List<(SentUpload Upload, TaskCompletionSource<CloudQuota> Answer)> batch;
            lock (_gate)
            {
                // Read and written under the same lock as ConfirmAsync's check, so a track is either in this
                // batch or starts the next one.
                if (_waiting.Count == 0)
                {
                    _sending = false;
                    return;
                }
                batch = _waiting.GetRange(0, Math.Min(_waiting.Count, RpmCloudClient.MostConfirmed));
                _waiting.RemoveRange(0, batch.Count);
            }

            try
            {
                var said = await AskAsync([.. batch.Select(b => b.Upload)]).ConfigureAwait(false);
                for (var i = 0; i < batch.Count; i++)
                    Answer(batch[i].Upload, batch[i].Answer, said.Items.ElementAtOrDefault(i), said.Quota);
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested)
            {
                foreach (var (_, answer) in batch)
                    answer.SetCanceled(run);
            }
            catch (Exception ex)
            {
                foreach (var (_, answer) in batch)
                    answer.TrySetException(ex);
            }
        }
    }

    private static void Answer(
        SentUpload upload, TaskCompletionSource<CloudQuota> answer, ConfirmedUpload? said, CloudQuota quota)
    {
        if (said is null || said.RpmId != upload.RpmId)
            answer.SetException(new CloudRejectedException("The confirmation does not name this upload."));
        else if (said.Status == (int)HttpStatusCode.OK)
            answer.SetResult(quota);
        else if (said.Status == (int)HttpStatusCode.RequestEntityTooLarge)
            answer.SetException(new CloudQuotaExceededException(quota.UsedBytes, quota.QuotaBytes));
        else
            answer.SetException(new CloudRejectedException(
                said.Message ?? $"The confirmation answered {said.Status}."));
    }

    /// <summary>Sent again when no answer came. The retries below this one do not send a POST twice, because
    /// most are not safe to repeat. This one is: the service gives the same answer for a track it has
    /// already.</summary>
    private async Task<ConfirmedUploads> AskAsync(IReadOnlyList<SentUpload> uploads)
    {
        for (var attempt = 1; ; attempt++)
        {
            run.ThrowIfCancellationRequested();
            try
            {
                return await send(uploads, run).ConfigureAwait(false);
            }
            catch (Exception ex) when (
                // The app's own gate refused the request. The whole run stops for that.
                ex is not CloudOfflineException
                && attempt < Tries && TransientHttp.GotNoAnswer(ex) && !run.IsCancellationRequested)
            {
                await Cancellable.DelayAsync(TimeSpan.FromSeconds(1 << (attempt - 1)), clock, run).ConfigureAwait(false);
            }
        }
    }
}
