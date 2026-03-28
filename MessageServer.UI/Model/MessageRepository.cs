namespace MessageServer.UI.Model;

using System.Text.Json;

internal sealed class MessageRepository
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly string _dataFilePath;

    public MessageRepository(string dataFilePath)
    {
        _dataFilePath = dataFilePath;
    }

    public async Task AddAsync(StoredMessage message, CancellationToken cancellationToken)
    {
        await _mutex.WaitAsync(cancellationToken);

        try
        {
            var messages = await ReadAllCoreAsync(cancellationToken);
            messages.Add(message);
            await WriteAllCoreAsync(messages, cancellationToken);
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<IReadOnlyList<StoredMessage>> ListAsync(string? sender, CancellationToken cancellationToken)
    {
        await _mutex.WaitAsync(cancellationToken);

        try
        {
            var messages = await ReadAllCoreAsync(cancellationToken);
            return ApplySenderFilter(messages, sender)
                .OrderByDescending(message => message.CreatedUtc)
                .ToArray();
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async Task<IReadOnlyList<StoredMessage>> DownloadAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        await _mutex.WaitAsync(cancellationToken);

        try
        {
            var messages = await ReadAllCoreAsync(cancellationToken);
            var idSet = ids.Count == 0 ? null : ids.ToHashSet();

            return messages
                .Where(message => idSet is null || idSet.Contains(message.Id))
                .OrderBy(message => message.CreatedUtc)
                .ToArray();
        }
        finally
        {
            _mutex.Release();
        }
    }

    private async Task<List<StoredMessage>> ReadAllCoreAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_dataFilePath))
        {
            return [];
        }

        await using var stream = File.OpenRead(_dataFilePath);
        var messages = await JsonSerializer.DeserializeAsync<List<StoredMessage>>(stream, SerializerOptions, cancellationToken);
        return messages ?? [];
    }

    private async Task WriteAllCoreAsync(IReadOnlyCollection<StoredMessage> messages, CancellationToken cancellationToken)
    {
        await using var stream = File.Create(_dataFilePath);
        await JsonSerializer.SerializeAsync(stream, messages, SerializerOptions, cancellationToken);
    }

    private static IEnumerable<StoredMessage> ApplySenderFilter(IEnumerable<StoredMessage> messages, string? sender)
    {
        if (string.IsNullOrWhiteSpace(sender))
        {
            return messages;
        }

        return messages.Where(message =>
            string.Equals(message.Sender, sender.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
