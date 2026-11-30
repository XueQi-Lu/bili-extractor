namespace BiliExtractor.Desktop.Services;

public static class StartupHealthCoordinator
{
    public static async Task<bool> RunAsync(
        Func<Task> initializeAsync,
        Func<bool> canConfirm,
        Action confirm,
        Action? afterConfirm = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await initializeAsync();
        }
        catch (Exception)
        {
            return false;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        try
        {
            if (!canConfirm())
            {
                return false;
            }

            confirm();
            afterConfirm?.Invoke();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}