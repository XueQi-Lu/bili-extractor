namespace BiliExtractor.Desktop.Services;

public sealed class StartupCloseState : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private bool _closeConfirmed;

    public bool CloseConfirmed => _closeConfirmed;

    public bool CanConfirmHealth => !_closeConfirmed && !_lifetime.IsCancellationRequested;

    public CancellationToken Token => _lifetime.Token;

    public bool ConfirmCloseIf(bool cancelRequested)
    {
        if (cancelRequested)
        {
            return false;
        }

        if (!_closeConfirmed)
        {
            _closeConfirmed = true;
            _lifetime.Cancel();
        }

        return true;
    }

    public void Dispose() => _lifetime.Dispose();
}