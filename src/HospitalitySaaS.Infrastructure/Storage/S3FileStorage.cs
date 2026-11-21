using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HospitalitySaaS.Infrastructure.Storage;

public sealed class S3FileStorage : IFileStorage
{
    private readonly AmazonS3Client _client;
    private readonly string _bucket;
    private readonly string? _publicBaseUrl;
    private readonly ILogger<S3FileStorage> _logger;

    public S3FileStorage(IConfiguration config, ILogger<S3FileStorage> logger)
    {
        _bucket = config["FileStorage:S3:Bucket"]
            ?? throw new InvalidOperationException("FileStorage:S3:Bucket is required.");
        _publicBaseUrl = config["FileStorage:S3:PublicBaseUrl"]?.TrimEnd('/');
        _logger = logger;

        var s3Config = new AmazonS3Config
        {
            RegionEndpoint = RegionEndpoint.GetBySystemName(
                config["FileStorage:S3:Region"] ?? "us-east-1"),
            ForcePathStyle = bool.TryParse(config["FileStorage:S3:ForcePathStyle"], out var forcePathStyle)
                && forcePathStyle
        };
        if (!string.IsNullOrWhiteSpace(config["FileStorage:S3:ServiceUrl"]))
            s3Config.ServiceURL = config["FileStorage:S3:ServiceUrl"];

        var accessKey = config["FileStorage:S3:AccessKey"];
        var secretKey = config["FileStorage:S3:SecretKey"];
        _client = accessKey is not null && secretKey is not null
            ? new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), s3Config)
            : new AmazonS3Client(s3Config);
    }

    public async Task<FileStorageResult> SaveAsync(
        string storageKey, string contentType, Stream content, CancellationToken ct)
    {
        try
        {
            var response = await _client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = _bucket,
                Key = storageKey,
                InputStream = content,
                ContentType = contentType
            }, ct);
            if (response.HttpStatusCode is not System.Net.HttpStatusCode.OK
                and not System.Net.HttpStatusCode.Created
                and not System.Net.HttpStatusCode.NoContent)
            {
                return new FileStorageResult(false, $"S3 returned {(int)response.HttpStatusCode}.", null, null);
            }

            var url = _publicBaseUrl is null
                ? $"s3://{_bucket}/{storageKey}"
                : $"{_publicBaseUrl}/{Uri.EscapeDataString(storageKey)}";
            return new FileStorageResult(true, null, storageKey, url);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save uploaded file {StorageKey}", storageKey);
            return new FileStorageResult(false, ex.Message, null, null);
        }
    }

    public async Task<bool> DeleteAsync(string storagePath, CancellationToken ct)
    {
        try
        {
            await _client.DeleteObjectAsync(new DeleteObjectRequest
            {
                BucketName = _bucket,
                Key = storagePath
            }, ct);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete uploaded file {StoragePath}", storagePath);
            return false;
        }
    }
}
