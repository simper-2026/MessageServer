namespace MessageServer.UI.Security;

using System.Text.Json;
using Microsoft.Extensions.Options;

internal sealed class FileSystemApprovedKeyStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string? _publicKeyDirectoryPath;
    private readonly string? _approvedKeysSnapshotPath;
    private readonly IReadOnlyList<ApprovedKeyOptions> _configuredKeys;
    private readonly ILogger<FileSystemApprovedKeyStore> _logger;

    public FileSystemApprovedKeyStore(IOptions<RequestSigningOptions> options, ILogger<FileSystemApprovedKeyStore> logger)
    {
        var settings = options.Value;
        _publicKeyDirectoryPath = string.IsNullOrWhiteSpace(settings.PublicKeyDirectoryPath) ? null : settings.PublicKeyDirectoryPath.Trim();
        _approvedKeysSnapshotPath = string.IsNullOrWhiteSpace(settings.ApprovedKeysSnapshotPath) ? null : settings.ApprovedKeysSnapshotPath.Trim();
        _configuredKeys = settings.Keys;
        _logger = logger;
    }

    public IReadOnlyList<ApprovedKeyOptions> LoadApprovedKeys()
    {
        var keysById = new Dictionary<string, ApprovedKeyOptions>(StringComparer.Ordinal);

        foreach (var key in _configuredKeys.Where(IsValidKey))
        {
            keysById[key.KeyId.Trim()] = Normalize(key);
        }

        foreach (var fileKey in LoadKeysFromDirectory())
        {
            keysById[fileKey.KeyId] = fileKey;
        }

        var approvedKeys = keysById.Values
            .OrderBy(key => key.KeyId, StringComparer.Ordinal)
            .ToArray();

        WriteSnapshot(approvedKeys);
        return approvedKeys;
    }

    private IEnumerable<ApprovedKeyOptions> LoadKeysFromDirectory()
    {
        if (string.IsNullOrWhiteSpace(_publicKeyDirectoryPath) || !Directory.Exists(_publicKeyDirectoryPath))
        {
            yield break;
        }

        foreach (var pemPath in Directory.EnumerateFiles(_publicKeyDirectoryPath, "*.pem", SearchOption.TopDirectoryOnly))
        {
            ApprovedKeyOptions? approvedKey = null;

            try
            {
                approvedKey = TryReadPemFile(pemPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _logger.LogWarning(ex, "Skipping public key file '{PemPath}'", pemPath);
            }

            if (approvedKey is not null)
            {
                yield return approvedKey;
            }
        }
    }

    private ApprovedKeyOptions? TryReadPemFile(string pemPath)
    {
        var fileName = Path.GetFileNameWithoutExtension(pemPath);
        var segments = fileName.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (segments.Length < 2)
        {
            throw new InvalidOperationException("Expected key file name format '<keyId>.<algorithm>.pem'.");
        }

        var algorithm = segments[^1].ToUpperInvariant();
        if (algorithm is not "RSA" and not "ECDSA")
        {
            throw new InvalidOperationException("File name algorithm suffix must be 'rsa' or 'ecdsa'.");
        }

        var keyId = string.Join('.', segments[..^1]);
        if (string.IsNullOrWhiteSpace(keyId))
        {
            throw new InvalidOperationException("Key id is required in the file name.");
        }

        var publicKeyPem = File.ReadAllText(pemPath).Trim();
        var approvedKey = new ApprovedKeyOptions
        {
            KeyId = keyId,
            Algorithm = algorithm,
            PublicKeyPem = publicKeyPem
        };

        return IsValidKey(approvedKey) ? approvedKey : null;
    }

    private void WriteSnapshot(IReadOnlyList<ApprovedKeyOptions> approvedKeys)
    {
        if (string.IsNullOrWhiteSpace(_approvedKeysSnapshotPath))
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(_approvedKeysSnapshotPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(approvedKeys, JsonOptions);
            File.WriteAllText(_approvedKeysSnapshotPath, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Failed to write approved key snapshot to '{SnapshotPath}'", _approvedKeysSnapshotPath);
        }
    }

    private static bool IsValidKey(ApprovedKeyOptions key)
    {
        return !string.IsNullOrWhiteSpace(key.KeyId)
            && !string.IsNullOrWhiteSpace(key.Algorithm)
            && !string.IsNullOrWhiteSpace(key.PublicKeyPem);
    }

    private static ApprovedKeyOptions Normalize(ApprovedKeyOptions key)
    {
        return new ApprovedKeyOptions
        {
            KeyId = key.KeyId.Trim(),
            Algorithm = key.Algorithm.Trim().ToUpperInvariant(),
            PublicKeyPem = key.PublicKeyPem.Trim()
        };
    }
}
