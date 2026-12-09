using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace Wedding_Proposal_BE.Shared.Infrastructure.Storage;

public class DigitalOceanSpacesStorageService : IObjectStorageService
{
    private readonly IAmazonS3 _s3Client;
    private readonly DigitalOceanSpacesOptions _options;

    public DigitalOceanSpacesStorageService(IAmazonS3 s3Client, IOptions<DigitalOceanSpacesOptions> options)
    {
        _s3Client = s3Client;
        _options = options.Value;
    }

    public async Task<string> UploadAsync(Stream content, string key, string contentType, CancellationToken cancellationToken = default)
    {
        var request = new PutObjectRequest
        {
            BucketName = _options.BucketName,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            CannedACL = S3CannedACL.PublicRead,
            AutoCloseStream = false,
        };

        await _s3Client.PutObjectAsync(request, cancellationToken);

        return $"{_options.CdnBaseUrl.TrimEnd('/')}/{key}";
    }

    public async Task UploadPrivateAsync(Stream content, string key, string contentType, CancellationToken cancellationToken = default)
    {
        var request = new PutObjectRequest
        {
            BucketName = _options.BucketName,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            CannedACL = S3CannedACL.Private,
            AutoCloseStream = false,
        };

        await _s3Client.PutObjectAsync(request, cancellationToken);
    }

    // Signed against the origin endpoint: the CDN only serves public objects.
    public string GetTemporaryUrl(string key, TimeSpan lifetime) =>
        _s3Client.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _options.BucketName,
            Key = key,
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(lifetime),
            // The SDK signs https links by default; follow the configured endpoint instead.
            Protocol = _options.ServiceUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? Protocol.HTTP : Protocol.HTTPS,
        });
}
