using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenBee.Agent.Configuration;
using OpenBee.Agent.Models;

namespace OpenBee.Agent.Services;

public sealed class ConversationMemoryService : IAsyncDisposable
{
    private const string MetaLastSummaryMessageId = "last_summary_message_id";
    private readonly AgentOptions _options;
    private readonly HttpClient _httpClient;
    private readonly string _connectionString;
    private readonly string _embeddingsEndpoint;
    private bool _initialized;

    public ConversationMemoryService(AgentOptions options, HttpClient httpClient, string baseDirectory)
    {
        _options = options;
        _httpClient = httpClient;

        var dbPath = options.MemoryDatabasePath;
        if (!Path.IsPathRooted(dbPath))
        {
            dbPath = Path.GetFullPath(Path.Combine(baseDirectory, dbPath));
        }

        var parent = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        _connectionString = $"Data Source={dbPath};Cache=Shared";
        _embeddingsEndpoint = $"{options.ApiBaseUrl.TrimEnd('/')}/embeddings";
    }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (!_options.MemoryEnabled || _initialized)
        {
            return;
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                CREATE TABLE IF NOT EXISTS memory_messages (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    role TEXT NOT NULL,
                    content TEXT NOT NULL,
                    created_utc TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS ix_memory_messages_created ON memory_messages(created_utc);

                CREATE TABLE IF NOT EXISTS memory_summaries (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    summary TEXT NOT NULL,
                    created_utc TEXT NOT NULL,
                    start_message_id INTEGER NOT NULL,
                    end_message_id INTEGER NOT NULL
                );

                CREATE INDEX IF NOT EXISTS ix_memory_summaries_created ON memory_summaries(created_utc);

                CREATE TABLE IF NOT EXISTS memory_items (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    kind TEXT NOT NULL,
                    content TEXT NOT NULL,
                    embedding_json TEXT NOT NULL,
                    hash TEXT NOT NULL UNIQUE,
                    importance REAL NOT NULL,
                    created_utc TEXT NOT NULL,
                    last_access_utc TEXT NOT NULL,
                    expires_utc TEXT
                );

                CREATE INDEX IF NOT EXISTS ix_memory_items_access ON memory_items(last_access_utc);
                CREATE INDEX IF NOT EXISTS ix_memory_items_expires ON memory_items(expires_utc);

                CREATE TABLE IF NOT EXISTS memory_meta (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );
                """;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        _initialized = true;
    }

    public async Task<string> BuildContextAsync(string userPrompt, ConversationState conversation, CancellationToken cancellationToken)
    {
        var shortContext = conversation.RenderForModel(
            _options.MemoryShortMaxMessages,
            maxTotalChars: Math.Max(1000, _options.MemoryShortMaxApproxTokens * 5),
            maxApproxTokens: _options.MemoryShortMaxApproxTokens);

        if (!_options.MemoryEnabled)
        {
            return shortContext;
        }

        await InitializeAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var latestSummary = await GetLatestSummaryAsync(cancellationToken);
        var relevantMemories = await GetRelevantMemoriesAsync(userPrompt, now, cancellationToken);
        var builder = new StringBuilder();

        builder.AppendLine("[Memoria curta]");
        builder.AppendLine(shortContext);

        if (!string.IsNullOrWhiteSpace(latestSummary))
        {
            builder.AppendLine();
            builder.AppendLine("[Resumo persistente]");
            builder.AppendLine(latestSummary);
        }

        if (relevantMemories.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("[Memorias relevantes]");
            foreach (var memory in relevantMemories)
            {
                builder.Append("- ").AppendLine(memory.Content);
            }
        }

        var charBudget = Math.Max(1200, _options.MemoryContextTokenBudget * 4);
        return TrimToBudget(builder.ToString().Trim(), charBudget);
    }

    public async Task RememberTurnAsync(string userPrompt, string assistantText, CancellationToken cancellationToken)
    {
        if (!_options.MemoryEnabled)
        {
            return;
        }

        await InitializeAsync(cancellationToken);

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var nowIso = now.ToString("O", CultureInfo.InvariantCulture);
        await InsertMessageAsync(connection, "user", userPrompt, nowIso, cancellationToken);
        await InsertMessageAsync(connection, "assistant", assistantText, nowIso, cancellationToken);

        var facts = ExtractFacts(userPrompt, assistantText);
        foreach (var fact in facts)
        {
            await UpsertMemoryItemAsync(connection, fact.Kind, fact.Content, fact.Importance, now, cancellationToken);
        }

        await ConsolidateSummaryIfNeededAsync(connection, now, cancellationToken);
        await CleanupExpiredAsync(connection, now, cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }

    private async Task InsertMessageAsync(SqliteConnection connection, string role, string content, string nowIso, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO memory_messages(role, content, created_utc)
            VALUES ($role, $content, $created_utc);
            """;
        command.Parameters.AddWithValue("$role", role);
        command.Parameters.AddWithValue("$content", content.Trim());
        command.Parameters.AddWithValue("$created_utc", nowIso);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<string> GetLatestSummaryAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT summary
            FROM memory_summaries
            ORDER BY id DESC
            LIMIT 1;
            """;
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value?.ToString() ?? string.Empty;
    }

    private async Task<List<MemoryMatch>> GetRelevantMemoriesAsync(
        string userPrompt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var queryEmbedding = await CreateEmbeddingAsync(userPrompt, cancellationToken);

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        var candidates = new List<(long Id, string Content, float[] Embedding, double Importance, DateTimeOffset CreatedAt)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                SELECT id, content, embedding_json, importance, created_utc
                FROM memory_items
                WHERE expires_utc IS NULL OR expires_utc > $now_utc
                ORDER BY last_access_utc DESC, id DESC
                LIMIT 800;
                """;
            command.Parameters.AddWithValue("$now_utc", now.ToString("O", CultureInfo.InvariantCulture));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var id = reader.GetInt64(0);
                var content = reader.GetString(1);
                var embeddingJson = reader.GetString(2);
                var importance = reader.GetDouble(3);
                var createdUtc = DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture);
                var embedding = DeserializeEmbedding(embeddingJson);
                if (embedding.Length == 0)
                {
                    continue;
                }

                candidates.Add((id, content, embedding, importance, createdUtc));
            }
        }

        var scored = candidates
            .Select(candidate =>
            {
                var cosine = CosineSimilarity(queryEmbedding, candidate.Embedding);
                var ageDays = Math.Max(0, (now - candidate.CreatedAt).TotalDays);
                var recencyBoost = 1.0 + (ageDays <= 7 ? 0.15 : Math.Max(0.0, 0.12 - (ageDays / 365.0)));
                var finalScore = cosine * candidate.Importance * recencyBoost;
                return new MemoryMatch(candidate.Id, candidate.Content, finalScore);
            })
            .Where(match => match.Score >= _options.MemoryMinScore)
            .OrderByDescending(match => match.Score)
            .Take(Math.Max(1, _options.MemoryTopK))
            .ToList();

        if (scored.Count > 0)
        {
            var nowIso = now.ToString("O", CultureInfo.InvariantCulture);
            foreach (var match in scored)
            {
                await using var update = connection.CreateCommand();
                update.CommandText = "UPDATE memory_items SET last_access_utc = $now WHERE id = $id;";
                update.Parameters.AddWithValue("$now", nowIso);
                update.Parameters.AddWithValue("$id", match.Id);
                await update.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        return scored;
    }

    private async Task UpsertMemoryItemAsync(
        SqliteConnection connection,
        string kind,
        string content,
        double importance,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        var normalized = NormalizeForHash(content);
        if (normalized.Length < 10)
        {
            return;
        }

        var hash = HashOf(normalized);
        var nowIso = now.ToString("O", CultureInfo.InvariantCulture);

        await using (var existingByHash = connection.CreateCommand())
        {
            existingByHash.CommandText = "SELECT id, importance FROM memory_items WHERE hash = $hash LIMIT 1;";
            existingByHash.Parameters.AddWithValue("$hash", hash);
            await using var reader = await existingByHash.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var existingId = reader.GetInt64(0);
                var existingImportance = reader.GetDouble(1);
                reader.Close();

                await using var update = connection.CreateCommand();
                update.CommandText =
                    """
                    UPDATE memory_items
                    SET importance = $importance, last_access_utc = $now
                    WHERE id = $id;
                    """;
                update.Parameters.AddWithValue("$importance", Math.Max(existingImportance, importance));
                update.Parameters.AddWithValue("$now", nowIso);
                update.Parameters.AddWithValue("$id", existingId);
                await update.ExecuteNonQueryAsync(cancellationToken);
                return;
            }
        }

        var embedding = await CreateEmbeddingAsync(content, cancellationToken);
        if (embedding.Length == 0)
        {
            return;
        }

        await using (var dedupe = connection.CreateCommand())
        {
            dedupe.CommandText =
                """
                SELECT embedding_json
                FROM memory_items
                WHERE kind = $kind
                ORDER BY id DESC
                LIMIT 200;
                """;
            dedupe.Parameters.AddWithValue("$kind", kind);
            await using var reader = await dedupe.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var existing = DeserializeEmbedding(reader.GetString(0));
                if (existing.Length == 0)
                {
                    continue;
                }

                if (CosineSimilarity(embedding, existing) >= _options.MemoryDedupSimilarity)
                {
                    return;
                }
            }
        }

        await using var insert = connection.CreateCommand();
        insert.CommandText =
            """
            INSERT INTO memory_items(kind, content, embedding_json, hash, importance, created_utc, last_access_utc, expires_utc)
            VALUES ($kind, $content, $embedding, $hash, $importance, $created, $last_access, $expires);
            """;
        insert.Parameters.AddWithValue("$kind", kind);
        insert.Parameters.AddWithValue("$content", content.Trim());
        insert.Parameters.AddWithValue("$embedding", JsonSerializer.Serialize(embedding));
        insert.Parameters.AddWithValue("$hash", hash);
        insert.Parameters.AddWithValue("$importance", importance);
        insert.Parameters.AddWithValue("$created", nowIso);
        insert.Parameters.AddWithValue("$last_access", nowIso);
        insert.Parameters.AddWithValue("$expires", now.AddDays(Math.Max(1, _options.MemoryTtlDays)).ToString("O", CultureInfo.InvariantCulture));
        await insert.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task ConsolidateSummaryIfNeededAsync(
        SqliteConnection connection,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var latestMessageId = await GetLastMessageIdAsync(connection, cancellationToken);
        if (latestMessageId <= 0)
        {
            return;
        }

        var lastSummaryMessageId = await GetMetaIntAsync(connection, MetaLastSummaryMessageId, cancellationToken);
        var delta = latestMessageId - lastSummaryMessageId;
        if (delta < Math.Max(10, _options.MemorySummaryEveryMessages))
        {
            return;
        }

        var batch = new List<(long Id, string Role, string Content)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                SELECT id, role, content
                FROM memory_messages
                WHERE id > $after
                ORDER BY id ASC
                LIMIT 120;
                """;
            command.Parameters.AddWithValue("$after", lastSummaryMessageId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                batch.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));
            }
        }

        if (batch.Count == 0)
        {
            return;
        }

        var summary = BuildHeuristicSummary(batch);
        if (string.IsNullOrWhiteSpace(summary))
        {
            return;
        }

        var startId = batch.First().Id;
        var endId = batch.Last().Id;
        var nowIso = now.ToString("O", CultureInfo.InvariantCulture);

        await using (var insert = connection.CreateCommand())
        {
            insert.CommandText =
                """
                INSERT INTO memory_summaries(summary, created_utc, start_message_id, end_message_id)
                VALUES ($summary, $created_utc, $start_id, $end_id);
                """;
            insert.Parameters.AddWithValue("$summary", summary);
            insert.Parameters.AddWithValue("$created_utc", nowIso);
            insert.Parameters.AddWithValue("$start_id", startId);
            insert.Parameters.AddWithValue("$end_id", endId);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await SetMetaAsync(connection, MetaLastSummaryMessageId, endId.ToString(CultureInfo.InvariantCulture), cancellationToken);
        await UpsertMemoryItemAsync(connection, "summary", summary, 1.2, now, cancellationToken);
    }

    private static string BuildHeuristicSummary(IReadOnlyList<(long Id, string Role, string Content)> batch)
    {
        var userRequests = batch
            .Where(item => item.Role.Equals("user", StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Content.Trim())
            .Where(text => text.Length > 5)
            .TakeLast(4)
            .ToArray();

        var assistantOutcomes = batch
            .Where(item => item.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Content.Trim())
            .Where(text => text.Length > 5)
            .TakeLast(4)
            .ToArray();

        if (userRequests.Length == 0 && assistantOutcomes.Length == 0)
        {
            return string.Empty;
        }

        var preferences = batch
            .Where(item => item.Role.Equals("user", StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Content)
            .Where(SeemsPreference)
            .TakeLast(3)
            .ToArray();

        var builder = new StringBuilder();
        builder.AppendLine("Resumo consolidado do historico recente:");
        if (userRequests.Length > 0)
        {
            builder.AppendLine("Solicitacoes recentes:");
            foreach (var item in userRequests)
            {
                builder.Append("- ").AppendLine(TrimTo(item, 180));
            }
        }

        if (assistantOutcomes.Length > 0)
        {
            builder.AppendLine("Resultados recentes:");
            foreach (var item in assistantOutcomes)
            {
                builder.Append("- ").AppendLine(TrimTo(item, 180));
            }
        }

        if (preferences.Length > 0)
        {
            builder.AppendLine("Preferencias detectadas:");
            foreach (var item in preferences)
            {
                builder.Append("- ").AppendLine(TrimTo(item, 160));
            }
        }

        return builder.ToString().Trim();
    }

    private static bool SeemsPreference(string text)
    {
        var normalized = text.ToLowerInvariant();
        return normalized.Contains("prefiro")
               || normalized.Contains("sempre")
               || normalized.Contains("evite")
               || normalized.Contains("use")
               || normalized.Contains("nao ");
    }

    private static List<MemoryCandidate> ExtractFacts(string userPrompt, string assistantText)
    {
        var items = new List<MemoryCandidate>();
        AddLines(items, userPrompt, "user_fact", 1.15, onlyPreferenceLike: true);
        AddLines(items, userPrompt, "task", 1.0, onlyPreferenceLike: false);
        AddLines(items, assistantText, "assistant_result", 0.9, onlyPreferenceLike: false);
        return items;
    }

    private static void AddLines(
        ICollection<MemoryCandidate> target,
        string source,
        string kind,
        double baseImportance,
        bool onlyPreferenceLike)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return;
        }

        var lines = source
            .Split(new[] { '\r', '\n', '.', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.Length >= 20)
            .Take(8);

        foreach (var line in lines)
        {
            if (onlyPreferenceLike && !SeemsPreference(line))
            {
                continue;
            }

            var importance = baseImportance;
            if (SeemsPreference(line))
            {
                importance += 0.2;
            }

            target.Add(new MemoryCandidate(kind, line, importance));
        }
    }

    private async Task<long> GetLastMessageIdAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(id), 0) FROM memory_messages;";
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(value ?? 0L, CultureInfo.InvariantCulture);
    }

    private static async Task<long> GetMetaIntAsync(SqliteConnection connection, string key, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM memory_meta WHERE key = $key LIMIT 1;";
        command.Parameters.AddWithValue("$key", key);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        if (value is null)
        {
            return 0;
        }

        return long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;
    }

    private static async Task SetMetaAsync(SqliteConnection connection, string key, string value, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO memory_meta(key, value)
            VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task CleanupExpiredAsync(SqliteConnection connection, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM memory_items WHERE expires_utc IS NOT NULL AND expires_utc <= $now;";
        command.Parameters.AddWithValue("$now", now.ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<float[]> CreateEmbeddingAsync(string text, CancellationToken cancellationToken)
    {
        var normalized = NormalizeForHash(text);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return Array.Empty<float>();
        }

        try
        {
            var model = string.IsNullOrWhiteSpace(_options.MemoryEmbeddingModel)
                ? "text-embedding-3-small"
                : _options.MemoryEmbeddingModel.Trim();
            var payload = JsonSerializer.Serialize(new { model, input = normalized });
            using var request = new HttpRequestMessage(HttpMethod.Post, _embeddingsEndpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
            request.Content = new StringContent(payload, Encoding.UTF8, "application/json");

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return HashedEmbedding(normalized);
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out var dataNode) || dataNode.ValueKind != JsonValueKind.Array)
            {
                return HashedEmbedding(normalized);
            }

            var first = dataNode.EnumerateArray().FirstOrDefault();
            if (first.ValueKind != JsonValueKind.Object
                || !first.TryGetProperty("embedding", out var embeddingNode)
                || embeddingNode.ValueKind != JsonValueKind.Array)
            {
                return HashedEmbedding(normalized);
            }

            var vector = new List<float>();
            foreach (var number in embeddingNode.EnumerateArray())
            {
                if (number.ValueKind == JsonValueKind.Number && number.TryGetSingle(out var value))
                {
                    vector.Add(value);
                }
            }

            return vector.Count == 0 ? HashedEmbedding(normalized) : NormalizeVector(vector.ToArray());
        }
        catch
        {
            return HashedEmbedding(normalized);
        }
    }

    private static float[] DeserializeEmbedding(string json)
    {
        try
        {
            var vector = JsonSerializer.Deserialize<float[]>(json);
            return vector is { Length: > 0 } ? vector : Array.Empty<float>();
        }
        catch
        {
            return Array.Empty<float>();
        }
    }

    private static string NormalizeForHash(string text)
    {
        return string.Join(
            ' ',
            text
                .Trim()
                .ToLowerInvariant()
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string HashOf(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes);
    }

    private static float[] HashedEmbedding(string text)
    {
        const int dimensions = 256;
        var vector = new float[dimensions];
        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
            var slot = hash[0] % dimensions;
            var sign = (hash[1] & 1) == 0 ? 1f : -1f;
            vector[slot] += sign * (1f + (hash[2] / 255f));
        }

        return NormalizeVector(vector);
    }

    private static float[] NormalizeVector(float[] vector)
    {
        var sum = 0d;
        for (var i = 0; i < vector.Length; i++)
        {
            sum += vector[i] * vector[i];
        }

        if (sum <= 0)
        {
            return vector;
        }

        var norm = (float)Math.Sqrt(sum);
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] /= norm;
        }

        return vector;
    }

    private static double CosineSimilarity(float[] left, float[] right)
    {
        if (left.Length == 0 || right.Length == 0)
        {
            return 0.0;
        }

        var len = Math.Min(left.Length, right.Length);
        double dot = 0;
        for (var i = 0; i < len; i++)
        {
            dot += left[i] * right[i];
        }

        return dot;
    }

    private static string TrimToBudget(string text, int maxChars)
    {
        if (text.Length <= maxChars)
        {
            return text;
        }

        return text[..maxChars];
    }

    private static string TrimTo(string text, int maxChars)
    {
        if (text.Length <= maxChars)
        {
            return text;
        }

        return text[..Math.Max(1, maxChars - 3)] + "...";
    }

    private sealed record MemoryMatch(long Id, string Content, double Score);
    private sealed record MemoryCandidate(string Kind, string Content, double Importance);
}
