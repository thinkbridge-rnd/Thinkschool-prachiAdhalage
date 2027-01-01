namespace ContentStorage.Application;

/// <summary>
/// Encryption stays inside ContentStorage: content is encrypted before it is
/// stored and decrypted only when an unlocked capsule is read. Not implemented yet.
/// </summary>
public interface IContentEncryptor
{
    Task<Stream> EncryptAsync(Stream plain, CancellationToken cancellationToken);

    Task<Stream> DecryptAsync(Stream encrypted, CancellationToken cancellationToken);
}
