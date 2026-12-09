namespace Wedding_Proposal_BE.Shared.Infrastructure.Storage;

public interface IObjectStorageService
{
    // Uploads content as a public-read object and returns its public (CDN) URL.
    Task<string> UploadAsync(Stream content, string key, string contentType, CancellationToken cancellationToken = default);

    // Uploads content as a private object (no public URL). Read it back only through
    // GetTemporaryUrl, e.g. for payment slips.
    Task UploadPrivateAsync(Stream content, string key, string contentType, CancellationToken cancellationToken = default);

    // A signed link to a private object that stops working after `lifetime`.
    string GetTemporaryUrl(string key, TimeSpan lifetime);
}
