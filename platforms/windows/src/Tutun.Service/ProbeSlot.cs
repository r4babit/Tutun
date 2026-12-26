namespace Tutun.Service;

/// Один запрос или один раунд выбора сервера. Вызывается под блокировкой Supervisor.
internal sealed class ProbeSlot
{
    CancellationTokenSource? active;

    public bool TryBegin(out CancellationToken token)
    {
        token = default;
        if (active != null) return false;
        active = new CancellationTokenSource();
        token = active.Token;
        return true;
    }

    public bool Complete(CancellationToken token)
    {
        if (active == null || active.Token != token) return false;
        active.Dispose();
        active = null;
        return true;
    }

    public void Cancel()
    {
        if (active == null) return;
        active.Cancel();
        active.Dispose();
        active = null;
    }
}
