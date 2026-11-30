namespace BiliExtractor.Core.Security;

public interface ICredentialBackend
{
    string Name { get; }

    bool IsAvailable { get; }

    Task<byte[]?> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(byte[] payload, CancellationToken cancellationToken = default);

    Task DeleteAsync(CancellationToken cancellationToken = default);
}