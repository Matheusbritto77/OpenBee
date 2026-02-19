using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenBee.Agent.Configuration;
using OpenBee.Agent.Models;

namespace OpenBee.Agent.Services;

public sealed class ProceduralMemoryService : IAsyncDisposable
{
    private const string StatusActive = "active";
    private const string StatusDeprecated = "deprecated";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly AgentOptions _options;
    private readonly HttpClient _httpClient;
    private readonly string _connectionString;
    private readonly string _chatCompletionsEndpoint;
    private readonly string _embeddingsEndpoint;
    private readonly string _evidenceRootPath;
    private bool _initialized;

    public ProceduralMemoryService(AgentOptions options, HttpClient httpClient, string baseDirectory)
    {
        _options = options;
        _httpClient = httpClient;

        var dbPath = options.LearningDatabasePath;
        if (!Path.IsPathRooted(dbPath))
        {
            dbPath = Path.GetFullPath(Path.Combine(baseDirectory, dbPath));
        }

        var evidencePath = options.LearningEvidencePath;
        if (!Path.IsPathRooted(evidencePath))
        {
            evidencePath = Path.GetFullPath(Path.Combine(baseDirectory, evidencePath));
        }

        var dbParent = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrWhiteSpace(dbParent))
        {
            Directory.CreateDirectory(dbParent);
        }

        Directory.CreateDirectory(evidencePath);

        _evidenceRootPath = evidencePath;
        _connectionString = $"Data Source={dbPath};Cache=Shared";
        _chatCompletionsEndpoint = $"{options.ApiBaseUrl.TrimEnd('/')}/chat/completions";
        _embeddingsEndpoint = $"{options.ApiBaseUrl.TrimEnd('/')}/embeddings";
    }

    public string EvidenceRootPath => _evidenceRootPath;

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (!_options.LearningEnabled || _initialized)
        {
            return;
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS learning_sessions (
                session_id TEXT PRIMARY KEY,
                task_name TEXT NOT NULL,
                app_context TEXT NOT NULL,
                success_criteria TEXT NOT NULL,
                forbidden_outcomes TEXT NOT NULL,
                status TEXT NOT NULL,
                started_utc TEXT NOT NULL,
                ended_utc TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_learning_sessions_status ON learning_sessions(status);
            CREATE INDEX IF NOT EXISTS ix_learning_sessions_started ON learning_sessions(started_utc);

            CREATE TABLE IF NOT EXISTS learning_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                session_id TEXT NOT NULL,
                seq INTEGER NOT NULL,
                captured_utc TEXT NOT NULL,
                evidence_path TEXT NOT NULL,
                frame_hash TEXT NOT NULL,
                hash_distance REAL NOT NULL,
                activity_score REAL NOT NULL,
                cursor_x REAL NOT NULL,
                cursor_y REAL NOT NULL,
                annotation TEXT,
                metadata_json TEXT NOT NULL,
                FOREIGN KEY(session_id) REFERENCES learning_sessions(session_id)
            );
            CREATE INDEX IF NOT EXISTS ix_learning_events_session_seq ON learning_events(session_id, seq);
            CREATE INDEX IF NOT EXISTS ix_learning_events_session_activity ON learning_events(session_id, activity_score DESC);

            CREATE TABLE IF NOT EXISTS learning_annotations (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                session_id TEXT NOT NULL,
                created_utc TEXT NOT NULL,
                text TEXT NOT NULL,
                FOREIGN KEY(session_id) REFERENCES learning_sessions(session_id)
            );
            CREATE INDEX IF NOT EXISTS ix_learning_annotations_session ON learning_annotations(session_id, id);

            CREATE TABLE IF NOT EXISTS procedural_memories (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                memory_id TEXT NOT NULL,
                version INTEGER NOT NULL,
                status TEXT NOT NULL,
                task_name TEXT NOT NULL,
                app_context TEXT NOT NULL,
                intent_tags_json TEXT NOT NULL,
                preconditions_json TEXT NOT NULL,
                steps_json TEXT NOT NULL,
                postconditions_json TEXT NOT NULL,
                recovery_paths_json TEXT NOT NULL,
                evidence_refs_json TEXT NOT NULL,
                negative_patterns_json TEXT NOT NULL,
                confidence REAL NOT NULL,
                source_summary TEXT NOT NULL,
                embedding_json TEXT NOT NULL,
                score_boost REAL NOT NULL DEFAULT 0,
                session_id TEXT,
                created_utc TEXT NOT NULL,
                supersedes_row_id INTEGER,
                UNIQUE(memory_id, version)
            );
            CREATE INDEX IF NOT EXISTS ix_procedural_memories_memory_version ON procedural_memories(memory_id, version DESC);
            CREATE INDEX IF NOT EXISTS ix_procedural_memories_status ON procedural_memories(status);
            CREATE INDEX IF NOT EXISTS ix_procedural_memories_created ON procedural_memories(created_utc DESC);

            CREATE TABLE IF NOT EXISTS procedural_memory_relations (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                source_memory_id TEXT NOT NULL,
                source_version INTEGER NOT NULL,
                target_memory_id TEXT NOT NULL,
                target_version INTEGER NOT NULL,
                relation_type TEXT NOT NULL,
                weight REAL NOT NULL,
                created_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_procedural_relations_source
                ON procedural_memory_relations(source_memory_id, source_version);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);

        _initialized = true;
    }

    public async Task<LearningSessionInfo> StartLearningSessionAsync(
        LearningSessionRequest request,
        CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        EnsureLearningEnabled();

        var now = DateTimeOffset.UtcNow;
        var sessionId = $"lsn_{Guid.NewGuid():N}"[..16];

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO learning_sessions(
                session_id, task_name, app_context, success_criteria, forbidden_outcomes, status, started_utc, ended_utc)
            VALUES(
                $session_id, $task_name, $app_context, $success_criteria, $forbidden_outcomes, $status, $started_utc, NULL);
            """;
        command.Parameters.AddWithValue("$session_id", sessionId);
        command.Parameters.AddWithValue("$task_name", request.TaskName.Trim());
        command.Parameters.AddWithValue("$app_context", request.AppContext.Trim());
        command.Parameters.AddWithValue("$success_criteria", request.SuccessCriteria.Trim());
        command.Parameters.AddWithValue("$forbidden_outcomes", request.ForbiddenOutcomes.Trim());
        command.Parameters.AddWithValue("$status", "active");
        command.Parameters.AddWithValue("$started_utc", now.ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken);

        var sessionEvidenceDir = Path.Combine(_evidenceRootPath, sessionId);
        Directory.CreateDirectory(sessionEvidenceDir);

        return new LearningSessionInfo
        {
            SessionId = sessionId,
            TaskName = request.TaskName.Trim(),
            AppContext = request.AppContext.Trim(),
            SuccessCriteria = request.SuccessCriteria.Trim(),
            ForbiddenOutcomes = request.ForbiddenOutcomes.Trim(),
            Status = "active",
            StartedAt = now,
            EndedAt = null,
            CapturedEvents = 0
        };
    }

    public async Task AddAnnotationAsync(string sessionId, string annotation, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        EnsureLearningEnabled();

        var normalized = annotation?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return;
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO learning_annotations(session_id, created_utc, text)
            VALUES($session_id, $created_utc, $text);
            """;
        command.Parameters.AddWithValue("$session_id", sessionId);
        command.Parameters.AddWithValue("$created_utc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$text", normalized);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task RecordFrameEventAsync(LearningFrameEvent frameEvent, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        EnsureLearningEnabled();

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO learning_events(
                session_id, seq, captured_utc, evidence_path, frame_hash, hash_distance,
                activity_score, cursor_x, cursor_y, annotation, metadata_json)
            VALUES(
                $session_id, $seq, $captured_utc, $evidence_path, $frame_hash, $hash_distance,
                $activity_score, $cursor_x, $cursor_y, $annotation, $metadata_json);
            """;
        command.Parameters.AddWithValue("$session_id", frameEvent.SessionId);
        command.Parameters.AddWithValue("$seq", frameEvent.Sequence);
        command.Parameters.AddWithValue("$captured_utc", frameEvent.CapturedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$evidence_path", frameEvent.EvidencePath);
        command.Parameters.AddWithValue("$frame_hash", frameEvent.FrameHash);
        command.Parameters.AddWithValue("$hash_distance", frameEvent.HashDistance);
        command.Parameters.AddWithValue("$activity_score", frameEvent.ActivityScore);
        command.Parameters.AddWithValue("$cursor_x", frameEvent.CursorX);
        command.Parameters.AddWithValue("$cursor_y", frameEvent.CursorY);
        command.Parameters.AddWithValue("$annotation", frameEvent.Annotation);
        command.Parameters.AddWithValue("$metadata_json", string.IsNullOrWhiteSpace(frameEvent.MetadataJson) ? "{}" : frameEvent.MetadataJson);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<LearningStopResult> StopLearningSessionAsync(
        string sessionId,
        bool synthesizeProceduralMemory,
        CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        EnsureLearningEnabled();

        var now = DateTimeOffset.UtcNow;
        await using (var connection = new SqliteConnection(_connectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                UPDATE learning_sessions
                SET status = $status, ended_utc = $ended_utc
                WHERE session_id = $session_id;
                """;
            command.Parameters.AddWithValue("$status", "completed");
            command.Parameters.AddWithValue("$ended_utc", now.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$session_id", sessionId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var session = await GetSessionAsync(sessionId, cancellationToken)
            ?? throw new InvalidOperationException($"Sessao de aprendizado nao encontrada: {sessionId}");

        ProceduralMemoryDocument? generated = null;
        if (synthesizeProceduralMemory)
        {
            generated = await SynthesizeAndStoreProceduralMemoryAsync(sessionId, cancellationToken);
        }

        var summary = generated is null
            ? $"Sessao {sessionId} encerrada com {session.CapturedEvents} keyframes."
            : $"Sessao {sessionId} encerrada. Memoria procedural criada: {generated.MemoryId}@v{generated.Version}.";

        return new LearningStopResult
        {
            Session = session,
            GeneratedMemory = generated,
            Summary = summary
        };
    }

    public async Task<LearningSessionInfo?> GetSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        if (!_options.LearningEnabled)
        {
            return null;
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT
                s.session_id,
                s.task_name,
                s.app_context,
                s.success_criteria,
                s.forbidden_outcomes,
                s.status,
                s.started_utc,
                s.ended_utc,
                COALESCE(e.events_count, 0)
            FROM learning_sessions s
            LEFT JOIN (
                SELECT session_id, COUNT(*) AS events_count
                FROM learning_events
                GROUP BY session_id
            ) e ON e.session_id = s.session_id
            WHERE s.session_id = $session_id
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$session_id", sessionId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new LearningSessionInfo
        {
            SessionId = reader.GetString(0),
            TaskName = reader.GetString(1),
            AppContext = reader.GetString(2),
            SuccessCriteria = reader.GetString(3),
            ForbiddenOutcomes = reader.GetString(4),
            Status = reader.GetString(5),
            StartedAt = DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
            EndedAt = reader.IsDBNull(7) ? null : DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture),
            CapturedEvents = reader.GetInt32(8)
        };
    }

    public async Task<IReadOnlyList<LearningSessionInfo>> ListRecentSessionsAsync(int limit, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        if (!_options.LearningEnabled)
        {
            return Array.Empty<LearningSessionInfo>();
        }

        var maxRows = Math.Clamp(limit, 1, 50);
        var sessions = new List<LearningSessionInfo>(maxRows);
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT
                s.session_id,
                s.task_name,
                s.app_context,
                s.success_criteria,
                s.forbidden_outcomes,
                s.status,
                s.started_utc,
                s.ended_utc,
                COALESCE(e.events_count, 0)
            FROM learning_sessions s
            LEFT JOIN (
                SELECT session_id, COUNT(*) AS events_count
                FROM learning_events
                GROUP BY session_id
            ) e ON e.session_id = s.session_id
            ORDER BY s.started_utc DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", maxRows);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            sessions.Add(new LearningSessionInfo
            {
                SessionId = reader.GetString(0),
                TaskName = reader.GetString(1),
                AppContext = reader.GetString(2),
                SuccessCriteria = reader.GetString(3),
                ForbiddenOutcomes = reader.GetString(4),
                Status = reader.GetString(5),
                StartedAt = DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture),
                EndedAt = reader.IsDBNull(7) ? null : DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture),
                CapturedEvents = reader.GetInt32(8)
            });
        }

        return sessions;
    }

    public async Task<string> BuildExecutionContextAsync(string userPrompt, CancellationToken cancellationToken)
    {
        var matches = await SearchRelevantMemoriesAsync(userPrompt, cancellationToken);
        if (matches.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        builder.AppendLine("[Memorias procedurais relevantes]");
        foreach (var match in matches)
        {
            var memory = match.Memory;
            builder.AppendLine($"- memoria: {memory.MemoryId}@v{memory.Version} | score={match.Score:F3} | confianca={memory.Confidence:F2}");
            builder.AppendLine($"  tarefa: {memory.TaskName}");
            if (!string.IsNullOrWhiteSpace(memory.AppContext))
            {
                builder.AppendLine($"  contexto: {memory.AppContext}");
            }

            foreach (var step in memory.Steps.OrderBy(s => s.Index).Take(4))
            {
                builder.AppendLine($"  passo {step.Index}: {step.Action} -> {step.Target} (confirmar: {step.Confirmation})");
            }
        }

        return builder.ToString().Trim();
    }

    public async Task<IReadOnlyList<ProceduralMemoryMatch>> SearchRelevantMemoriesAsync(
        string userPrompt,
        CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        EnsureLearningEnabled();

        if (string.IsNullOrWhiteSpace(userPrompt))
        {
            return Array.Empty<ProceduralMemoryMatch>();
        }

        var promptEmbedding = await CreateEmbeddingAsync(userPrompt, cancellationToken);
        var promptTokens = Tokenize(userPrompt);
        var rows = await ReadLatestRowsAsync(statusFilter: StatusActive, limit: 300, cancellationToken);
        if (rows.Count == 0)
        {
            return Array.Empty<ProceduralMemoryMatch>();
        }

        var scored = new List<ProceduralMemoryMatch>();
        foreach (var row in rows)
        {
            var memory = MapToMemory(row);
            var docEmbedding = DeserializeEmbedding(row.EmbeddingJson);
            var cosine = CosineSimilarity(promptEmbedding, docEmbedding);
            var lexical = ComputeLexicalScore(promptTokens, memory);
            var relationBoost = row.RelationWeight * 0.05;
            var finalScore =
                (cosine * 0.70) +
                (lexical * 0.20) +
                (memory.Confidence * 0.10) +
                row.ScoreBoost +
                relationBoost;

            if (finalScore < _options.ProceduralMemoryMinScore)
            {
                continue;
            }

            scored.Add(new ProceduralMemoryMatch
            {
                Memory = memory,
                Score = finalScore
            });
        }

        return scored
            .OrderByDescending(match => match.Score)
            .Take(Math.Max(1, _options.ProceduralMemoryTopK))
            .ToArray();
    }

    public async Task<IReadOnlyList<ProceduralMemoryDocument>> ListLatestMemoriesAsync(
        int limit,
        string? statusFilter,
        CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        EnsureLearningEnabled();

        var rows = await ReadLatestRowsAsync(statusFilter, limit, cancellationToken);
        return rows.Select(MapToMemory).ToArray();
    }

    public async Task<ProceduralMemoryDocument?> ReinforceMemoryAsync(
        string identifier,
        string reinforcementNote,
        CancellationToken cancellationToken)
    {
        var target = await ResolveMemoryRowAsync(identifier, cancellationToken);
        if (target is null)
        {
            return null;
        }

        var updatedSummary =
            string.IsNullOrWhiteSpace(reinforcementNote)
                ? target.SourceSummary + " Reforco confirmado em execucao recente."
                : $"{target.SourceSummary} Reforco: {reinforcementNote.Trim()}";

        return await CreateNewVersionAsync(
            baseRow: target,
            updatedStatus: StatusActive,
            updatedSummary: updatedSummary,
            confidenceDelta: +0.05,
            scoreBoostDelta: +0.06,
            correctionNote: string.Empty,
            cancellationToken: cancellationToken);
    }

    public async Task<ProceduralMemoryDocument?> CorrectMemoryAsync(
        string identifier,
        string correction,
        CancellationToken cancellationToken)
    {
        var target = await ResolveMemoryRowAsync(identifier, cancellationToken);
        if (target is null)
        {
            return null;
        }

        var correctionNote = correction?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(correctionNote))
        {
            throw new InvalidOperationException("Correcao nao pode ser vazia.");
        }

        var updatedSummary = $"{target.SourceSummary} Correcao aplicada: {correctionNote}.";
        return await CreateNewVersionAsync(
            baseRow: target,
            updatedStatus: StatusActive,
            updatedSummary: updatedSummary,
            confidenceDelta: -0.03,
            scoreBoostDelta: +0.02,
            correctionNote: correctionNote,
            cancellationToken: cancellationToken);
    }

    public async Task<ProceduralMemoryDocument?> DeprecateMemoryAsync(
        string identifier,
        string reason,
        CancellationToken cancellationToken)
    {
        var target = await ResolveMemoryRowAsync(identifier, cancellationToken);
        if (target is null)
        {
            return null;
        }

        var note = reason?.Trim() ?? "Memoria removida por solicitacao do usuario.";
        var updatedSummary = $"{target.SourceSummary} [Deprecated] {note}";

        return await CreateNewVersionAsync(
            baseRow: target,
            updatedStatus: StatusDeprecated,
            updatedSummary: updatedSummary,
            confidenceDelta: -0.25,
            scoreBoostDelta: -0.10,
            correctionNote: note,
            cancellationToken: cancellationToken);
    }

    public async Task<ProceduralMemoryDocument?> SynthesizeAndStoreProceduralMemoryAsync(
        string sessionId,
        CancellationToken cancellationToken)
    {
        var session = await GetSessionAsync(sessionId, cancellationToken)
            ?? throw new InvalidOperationException($"Sessao nao encontrada: {sessionId}");

        var events = await ReadLearningEventsAsync(sessionId, cancellationToken);
        var annotations = await ReadAnnotationsAsync(sessionId, cancellationToken);
        if (events.Count == 0 && annotations.Count == 0)
        {
            return null;
        }

        var draft = await BuildSynthesisDraftAsync(session, events, annotations, cancellationToken);
        var memory = BuildMemoryFromDraft(sessionId, draft, events);
        var inserted = await InsertMemoryVersionAsync(memory, sessionId, null, 0, cancellationToken);
        await LinkRelatedMemoriesAsync(inserted, cancellationToken);
        return memory;
    }

    private async Task<LearningSynthesisDraft> BuildSynthesisDraftAsync(
        LearningSessionInfo session,
        IReadOnlyList<LearningFrameEvent> events,
        IReadOnlyList<string> annotations,
        CancellationToken cancellationToken)
    {
        try
        {
            var modelDraft = await TrySynthesizeWithModelAsync(session, events, annotations, cancellationToken);
            if (modelDraft is not null)
            {
                return modelDraft;
            }
        }
        catch
        {
            // fallback heuristico
        }

        return BuildHeuristicDraft(session, events, annotations);
    }

    private async Task<LearningSynthesisDraft?> TrySynthesizeWithModelAsync(
        LearningSessionInfo session,
        IReadOnlyList<LearningFrameEvent> events,
        IReadOnlyList<string> annotations,
        CancellationToken cancellationToken)
    {
        var evidenceSnippets = events
            .OrderByDescending(item => item.ActivityScore)
            .ThenBy(item => item.Sequence)
            .Take(Math.Max(1, _options.LearningSynthesisMaxFrames))
            .ToArray();

        var userContent = new List<object>
        {
            new
            {
                type = "text",
                text = BuildSynthesisPromptText(session, evidenceSnippets, annotations)
            }
        };

        foreach (var evidence in evidenceSnippets)
        {
            if (!File.Exists(evidence.EvidencePath))
            {
                continue;
            }

            var bytes = await File.ReadAllBytesAsync(evidence.EvidencePath, cancellationToken);
            var dataUrl = $"data:image/jpeg;base64,{Convert.ToBase64String(bytes)}";
            userContent.Add(new
            {
                type = "image_url",
                image_url = new
                {
                    url = dataUrl
                }
            });
        }

        var payload = new
        {
            model = _options.Model,
            temperature = 0.1,
            messages = new object[]
            {
                new
                {
                    role = "system",
                    content = """
                    Voce transforma sessoes de aprendizado de automacao em memoria procedural precisa.
                    Retorne JSON valido, sem markdown, com o formato:
                    {
                      "task_name": "string",
                      "app_context": "string",
                      "intent_tags": ["tag1","tag2"],
                      "preconditions": ["..."],
                      "steps": [{"index":1,"action":"...","target":"...","confirmation":"..."}],
                      "postconditions": ["..."],
                      "recovery_paths": [{"trigger":"...","action":"..."}],
                      "negative_patterns": ["..."],
                      "confidence": 0.0,
                      "source_summary": "..."
                    }
                    Regras:
                    - passos concretos e verificaveis
                    - nada vago
                    - pelo menos 3 passos
                    - confidence entre 0.35 e 0.95
                    """
                },
                new
                {
                    role = "user",
                    content = userContent.ToArray()
                }
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, _chatCompletionsEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        if (!TryExtractMessageContent(body, out var content))
        {
            return null;
        }

        var parsed = JsonSerializer.Deserialize<ModelSynthesisResponse>(StripMarkdownFences(content), SerializerOptions);
        if (parsed is null)
        {
            return null;
        }

        var steps = (parsed.Steps?.ToArray() ?? Array.Empty<ModelSynthesisStep>())
            .Where(step => step is not null && !string.IsNullOrWhiteSpace(step.Action))
            .Select((step, index) => new ProceduralStep
            {
                Index = step.Index <= 0 ? index + 1 : step.Index,
                Action = NormalizeText(step.Action, "Executar acao"),
                Target = NormalizeText(step.Target, "alvo nao especificado"),
                Confirmation = NormalizeText(step.Confirmation, "confirmar alteracao visual esperada")
            })
            .Take(12)
            .ToArray();

        if (steps.Length < 2)
        {
            return null;
        }

        return new LearningSynthesisDraft
        {
            TaskName = NormalizeText(parsed.TaskName, session.TaskName),
            AppContext = NormalizeText(parsed.AppContext, session.AppContext),
            IntentTags = NormalizeTags(parsed.IntentTags, session),
            Preconditions = NormalizeList(parsed.Preconditions, "Janela alvo visivel e focada."),
            Steps = steps,
            Postconditions = NormalizeList(parsed.Postconditions, session.SuccessCriteria),
            RecoveryPaths = NormalizeRecovery(parsed.RecoveryPaths),
            NegativePatterns = NormalizeList(parsed.NegativePatterns, session.ForbiddenOutcomes),
            Confidence = Math.Clamp(parsed.Confidence, 0.35, 0.95),
            SourceSummary = NormalizeText(parsed.SourceSummary, "Memoria sintetizada automaticamente da sessao de aprendizado.")
        };
    }

    private static LearningSynthesisDraft BuildHeuristicDraft(
        LearningSessionInfo session,
        IReadOnlyList<LearningFrameEvent> events,
        IReadOnlyList<string> annotations)
    {
        var cleanAnnotations = annotations
            .Select(item => item.Trim())
            .Where(item => item.Length >= 6)
            .Take(12)
            .ToArray();

        var inferredSteps = new List<ProceduralStep>
        {
            new()
            {
                Index = 1,
                Action = $"Abrir e focar o contexto alvo ({session.AppContext}).",
                Target = session.AppContext,
                Confirmation = "Janela principal visivel e recebendo input."
            }
        };

        var stepIndex = 2;
        foreach (var annotation in cleanAnnotations.Take(6))
        {
            inferredSteps.Add(new ProceduralStep
            {
                Index = stepIndex++,
                Action = annotation,
                Target = "Elemento descrito na anotacao do operador.",
                Confirmation = "Mudanca visual compativel com a anotacao."
            });
        }

        inferredSteps.Add(new ProceduralStep
        {
            Index = stepIndex,
            Action = "Executar validacao final da tarefa.",
            Target = session.SuccessCriteria,
            Confirmation = "Resultado final visivel no desktop."
        });

        return new LearningSynthesisDraft
        {
            TaskName = session.TaskName,
            AppContext = session.AppContext,
            IntentTags = DeriveTags(session.TaskName, session.AppContext, cleanAnnotations),
            Preconditions = new[]
            {
                "Desktop desbloqueado e janela alvo visivel.",
                $"Contexto inicial: {session.AppContext}"
            },
            Steps = inferredSteps.ToArray(),
            Postconditions = new[]
            {
                session.SuccessCriteria,
                "Fluxo concluido sem erros visuais aparentes."
            },
            RecoveryPaths = new[]
            {
                new RecoveryPath
                {
                    Trigger = "Tela nao mudar apos acao principal",
                    Action = "Revalidar foco da janela, reposicionar cursor no centro do alvo e repetir a acao com ajuste minimo."
                },
                new RecoveryPath
                {
                    Trigger = "Dialogo inesperado de permissao/erro",
                    Action = "Resolver o dialogo conforme seguranca definida e retomar no ultimo passo confirmado."
                }
            },
            NegativePatterns = new[]
            {
                session.ForbiddenOutcomes,
                "Nao finalizar tarefa sem confirmacao visual de sucesso."
            },
            Confidence = 0.58,
            SourceSummary = $"Memoria gerada por heuristica a partir de {cleanAnnotations.Length} anotacoes e {events.Count} keyframes."
        };
    }

    private string BuildSynthesisPromptText(
        LearningSessionInfo session,
        IReadOnlyList<LearningFrameEvent> evidenceSnippets,
        IReadOnlyList<string> annotations)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Sessao de aprendizado:");
        builder.AppendLine($"- session_id: {session.SessionId}");
        builder.AppendLine($"- tarefa: {session.TaskName}");
        builder.AppendLine($"- app_context: {session.AppContext}");
        builder.AppendLine($"- criterio_sucesso: {session.SuccessCriteria}");
        builder.AppendLine($"- proibido: {session.ForbiddenOutcomes}");
        builder.AppendLine($"- keyframes: {session.CapturedEvents}");
        builder.AppendLine();
        builder.AppendLine("Eventos de alta atividade:");
        foreach (var item in evidenceSnippets)
        {
            builder.AppendLine(
                $"- seq={item.Sequence}, activity={item.ActivityScore:F3}, cursor=({item.CursorX:F3},{item.CursorY:F3}), hash_distance={item.HashDistance:F3}");
        }

        if (annotations.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("Anotacoes do operador:");
            foreach (var note in annotations.Take(16))
            {
                builder.AppendLine($"- {note}");
            }
        }

        return builder.ToString().Trim();
    }

    private ProceduralMemoryDocument BuildMemoryFromDraft(
        string sessionId,
        LearningSynthesisDraft draft,
        IReadOnlyList<LearningFrameEvent> events)
    {
        return new ProceduralMemoryDocument
        {
            MemoryId = $"mem_{Guid.NewGuid():N}"[..16],
            Version = 1,
            Status = StatusActive,
            TaskName = draft.TaskName,
            AppContext = draft.AppContext,
            IntentTags = draft.IntentTags,
            Preconditions = draft.Preconditions,
            Steps = draft.Steps,
            Postconditions = draft.Postconditions,
            RecoveryPaths = draft.RecoveryPaths,
            EvidenceRefs = events
                .OrderByDescending(e => e.ActivityScore)
                .ThenBy(e => e.Sequence)
                .Take(Math.Max(1, _options.LearningSynthesisMaxFrames))
                .Select(e => e.EvidencePath)
                .ToArray(),
            NegativePatterns = draft.NegativePatterns,
            Confidence = Math.Clamp(draft.Confidence, 0.25, 0.99),
            SourceSummary = string.IsNullOrWhiteSpace(draft.SourceSummary)
                ? $"Memoria gerada da sessao {sessionId}"
                : draft.SourceSummary.Trim(),
            CreatedAt = DateTimeOffset.UtcNow
        };
    }

    private async Task<ProceduralMemoryDocument?> CreateNewVersionAsync(
        ProceduralMemoryRow baseRow,
        string updatedStatus,
        string updatedSummary,
        double confidenceDelta,
        double scoreBoostDelta,
        string correctionNote,
        CancellationToken cancellationToken)
    {
        var baseMemory = MapToMemory(baseRow);
        var updatedNegativePatterns = baseMemory.NegativePatterns.ToList();
        if (!string.IsNullOrWhiteSpace(correctionNote))
        {
            updatedNegativePatterns.Add($"Ajuste: {correctionNote.Trim()}");
        }

        var newDocument = new ProceduralMemoryDocument
        {
            MemoryId = baseMemory.MemoryId,
            Version = baseMemory.Version + 1,
            Status = updatedStatus,
            TaskName = baseMemory.TaskName,
            AppContext = baseMemory.AppContext,
            IntentTags = baseMemory.IntentTags,
            Preconditions = baseMemory.Preconditions,
            Steps = baseMemory.Steps,
            Postconditions = baseMemory.Postconditions,
            RecoveryPaths = baseMemory.RecoveryPaths,
            EvidenceRefs = baseMemory.EvidenceRefs,
            NegativePatterns = updatedNegativePatterns,
            Confidence = Math.Clamp(baseMemory.Confidence + confidenceDelta, 0.2, 0.99),
            SourceSummary = updatedSummary,
            CreatedAt = DateTimeOffset.UtcNow
        };

        var inserted = await InsertMemoryVersionAsync(
            memory: newDocument,
            sessionId: baseRow.SessionId,
            supersedesRowId: baseRow.Id,
            scoreBoost: baseRow.ScoreBoost + scoreBoostDelta,
            cancellationToken: cancellationToken);

        await AddRelationAsync(
            sourceMemoryId: inserted.MemoryId,
            sourceVersion: inserted.Version,
            targetMemoryId: baseRow.MemoryId,
            targetVersion: baseRow.Version,
            relationType: "supersedes",
            weight: 1.0,
            cancellationToken: cancellationToken);

        return newDocument;
    }

    private async Task<ProceduralMemoryRow> InsertMemoryVersionAsync(
        ProceduralMemoryDocument memory,
        string? sessionId,
        long? supersedesRowId,
        double scoreBoost,
        CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        EnsureLearningEnabled();

        var embeddingInput = BuildEmbeddingInput(memory);
        var embedding = await CreateEmbeddingAsync(embeddingInput, cancellationToken);
        var row = new ProceduralMemoryRow
        {
            MemoryId = memory.MemoryId,
            Version = memory.Version,
            Status = memory.Status,
            TaskName = memory.TaskName,
            AppContext = memory.AppContext,
            IntentTagsJson = JsonSerializer.Serialize(memory.IntentTags),
            PreconditionsJson = JsonSerializer.Serialize(memory.Preconditions),
            StepsJson = JsonSerializer.Serialize(memory.Steps),
            PostconditionsJson = JsonSerializer.Serialize(memory.Postconditions),
            RecoveryPathsJson = JsonSerializer.Serialize(memory.RecoveryPaths),
            EvidenceRefsJson = JsonSerializer.Serialize(memory.EvidenceRefs),
            NegativePatternsJson = JsonSerializer.Serialize(memory.NegativePatterns),
            Confidence = memory.Confidence,
            SourceSummary = memory.SourceSummary,
            EmbeddingJson = JsonSerializer.Serialize(embedding),
            ScoreBoost = scoreBoost,
            SessionId = sessionId,
            CreatedUtc = memory.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
            SupersedesRowId = supersedesRowId,
            RelationWeight = 0
        };

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO procedural_memories(
                memory_id, version, status, task_name, app_context, intent_tags_json, preconditions_json,
                steps_json, postconditions_json, recovery_paths_json, evidence_refs_json, negative_patterns_json,
                confidence, source_summary, embedding_json, score_boost, session_id, created_utc, supersedes_row_id)
            VALUES(
                $memory_id, $version, $status, $task_name, $app_context, $intent_tags_json, $preconditions_json,
                $steps_json, $postconditions_json, $recovery_paths_json, $evidence_refs_json, $negative_patterns_json,
                $confidence, $source_summary, $embedding_json, $score_boost, $session_id, $created_utc, $supersedes_row_id);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$memory_id", row.MemoryId);
        command.Parameters.AddWithValue("$version", row.Version);
        command.Parameters.AddWithValue("$status", row.Status);
        command.Parameters.AddWithValue("$task_name", row.TaskName);
        command.Parameters.AddWithValue("$app_context", row.AppContext);
        command.Parameters.AddWithValue("$intent_tags_json", row.IntentTagsJson);
        command.Parameters.AddWithValue("$preconditions_json", row.PreconditionsJson);
        command.Parameters.AddWithValue("$steps_json", row.StepsJson);
        command.Parameters.AddWithValue("$postconditions_json", row.PostconditionsJson);
        command.Parameters.AddWithValue("$recovery_paths_json", row.RecoveryPathsJson);
        command.Parameters.AddWithValue("$evidence_refs_json", row.EvidenceRefsJson);
        command.Parameters.AddWithValue("$negative_patterns_json", row.NegativePatternsJson);
        command.Parameters.AddWithValue("$confidence", row.Confidence);
        command.Parameters.AddWithValue("$source_summary", row.SourceSummary);
        command.Parameters.AddWithValue("$embedding_json", row.EmbeddingJson);
        command.Parameters.AddWithValue("$score_boost", row.ScoreBoost);
        command.Parameters.AddWithValue("$session_id", (object?)row.SessionId ?? DBNull.Value);
        command.Parameters.AddWithValue("$created_utc", row.CreatedUtc);
        command.Parameters.AddWithValue("$supersedes_row_id", (object?)row.SupersedesRowId ?? DBNull.Value);

        var insertedId = await command.ExecuteScalarAsync(cancellationToken);
        row.Id = Convert.ToInt64(insertedId ?? 0L, CultureInfo.InvariantCulture);
        return row;
    }

    private async Task LinkRelatedMemoriesAsync(ProceduralMemoryRow insertedRow, CancellationToken cancellationToken)
    {
        var latestRows = await ReadLatestRowsAsync(StatusActive, 200, cancellationToken);
        var insertedDoc = MapToMemory(insertedRow);
        var insertedEmbedding = DeserializeEmbedding(insertedRow.EmbeddingJson);
        var candidates = latestRows
            .Where(row => !string.Equals(row.MemoryId, insertedRow.MemoryId, StringComparison.OrdinalIgnoreCase))
            .Select(row =>
            {
                var doc = MapToMemory(row);
                var similarity = CosineSimilarity(insertedEmbedding, DeserializeEmbedding(row.EmbeddingJson));
                var lexical = ComputeLexicalScore(Tokenize(insertedDoc.TaskName + " " + insertedDoc.AppContext), doc);
                return new { Row = row, Score = (similarity * 0.8) + (lexical * 0.2) };
            })
            .Where(item => item.Score >= 0.42)
            .OrderByDescending(item => item.Score)
            .Take(3)
            .ToArray();

        foreach (var candidate in candidates)
        {
            await AddRelationAsync(
                insertedRow.MemoryId,
                insertedRow.Version,
                candidate.Row.MemoryId,
                candidate.Row.Version,
                "related",
                candidate.Score,
                cancellationToken);

            await AddRelationAsync(
                candidate.Row.MemoryId,
                candidate.Row.Version,
                insertedRow.MemoryId,
                insertedRow.Version,
                "related",
                candidate.Score,
                cancellationToken);
        }
    }

    private async Task AddRelationAsync(
        string sourceMemoryId,
        int sourceVersion,
        string targetMemoryId,
        int targetVersion,
        string relationType,
        double weight,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO procedural_memory_relations(
                source_memory_id, source_version, target_memory_id, target_version, relation_type, weight, created_utc)
            VALUES(
                $source_memory_id, $source_version, $target_memory_id, $target_version, $relation_type, $weight, $created_utc);
            """;
        command.Parameters.AddWithValue("$source_memory_id", sourceMemoryId);
        command.Parameters.AddWithValue("$source_version", sourceVersion);
        command.Parameters.AddWithValue("$target_memory_id", targetMemoryId);
        command.Parameters.AddWithValue("$target_version", targetVersion);
        command.Parameters.AddWithValue("$relation_type", relationType);
        command.Parameters.AddWithValue("$weight", Math.Clamp(weight, 0.01, 1.0));
        command.Parameters.AddWithValue("$created_utc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<ProceduralMemoryRow>> ReadLatestRowsAsync(
        string? statusFilter,
        int limit,
        CancellationToken cancellationToken)
    {
        var rows = new List<ProceduralMemoryRow>();
        var maxRows = Math.Clamp(limit, 1, 500);

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            WITH latest AS (
                SELECT memory_id, MAX(version) AS max_version
                FROM procedural_memories
                GROUP BY memory_id
            )
            SELECT
                pm.id,
                pm.memory_id,
                pm.version,
                pm.status,
                pm.task_name,
                pm.app_context,
                pm.intent_tags_json,
                pm.preconditions_json,
                pm.steps_json,
                pm.postconditions_json,
                pm.recovery_paths_json,
                pm.evidence_refs_json,
                pm.negative_patterns_json,
                pm.confidence,
                pm.source_summary,
                pm.embedding_json,
                pm.score_boost,
                pm.session_id,
                pm.created_utc,
                pm.supersedes_row_id,
                COALESCE(rel.weight_sum, 0) AS relation_weight
            FROM procedural_memories pm
            INNER JOIN latest l
                ON l.memory_id = pm.memory_id
                AND l.max_version = pm.version
            LEFT JOIN (
                SELECT source_memory_id, source_version, SUM(weight) AS weight_sum
                FROM procedural_memory_relations
                GROUP BY source_memory_id, source_version
            ) rel
                ON rel.source_memory_id = pm.memory_id
                AND rel.source_version = pm.version
            WHERE ($status_filter = '' OR pm.status = $status_filter)
            ORDER BY pm.created_utc DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$status_filter", statusFilter?.Trim().ToLowerInvariant() ?? string.Empty);
        command.Parameters.AddWithValue("$limit", maxRows);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new ProceduralMemoryRow
            {
                Id = reader.GetInt64(0),
                MemoryId = reader.GetString(1),
                Version = reader.GetInt32(2),
                Status = reader.GetString(3),
                TaskName = reader.GetString(4),
                AppContext = reader.GetString(5),
                IntentTagsJson = reader.GetString(6),
                PreconditionsJson = reader.GetString(7),
                StepsJson = reader.GetString(8),
                PostconditionsJson = reader.GetString(9),
                RecoveryPathsJson = reader.GetString(10),
                EvidenceRefsJson = reader.GetString(11),
                NegativePatternsJson = reader.GetString(12),
                Confidence = reader.GetDouble(13),
                SourceSummary = reader.GetString(14),
                EmbeddingJson = reader.GetString(15),
                ScoreBoost = reader.GetDouble(16),
                SessionId = reader.IsDBNull(17) ? null : reader.GetString(17),
                CreatedUtc = reader.GetString(18),
                SupersedesRowId = reader.IsDBNull(19) ? null : reader.GetInt64(19),
                RelationWeight = reader.GetDouble(20)
            });
        }

        return rows;
    }

    private async Task<ProceduralMemoryRow?> ResolveMemoryRowAsync(string identifier, CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        EnsureLearningEnabled();

        var token = identifier?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();

        if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rowId))
        {
            command.CommandText = "SELECT * FROM procedural_memories WHERE id = $id LIMIT 1;";
            command.Parameters.AddWithValue("$id", rowId);
        }
        else if (token.Contains('@', StringComparison.Ordinal))
        {
            var parts = token.Split('@', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !int.TryParse(parts[1].TrimStart('v', 'V'), out var version))
            {
                return null;
            }

            command.CommandText =
                """
                SELECT *
                FROM procedural_memories
                WHERE memory_id = $memory_id AND version = $version
                LIMIT 1;
                """;
            command.Parameters.AddWithValue("$memory_id", parts[0]);
            command.Parameters.AddWithValue("$version", version);
        }
        else
        {
            command.CommandText =
                """
                SELECT *
                FROM procedural_memories
                WHERE memory_id = $memory_id
                ORDER BY version DESC
                LIMIT 1;
                """;
            command.Parameters.AddWithValue("$memory_id", token);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return ReadProceduralRowFromStarSelect(reader);
    }

    private static ProceduralMemoryRow ReadProceduralRowFromStarSelect(SqliteDataReader reader)
    {
        return new ProceduralMemoryRow
        {
            Id = reader.GetInt64(0),
            MemoryId = reader.GetString(1),
            Version = reader.GetInt32(2),
            Status = reader.GetString(3),
            TaskName = reader.GetString(4),
            AppContext = reader.GetString(5),
            IntentTagsJson = reader.GetString(6),
            PreconditionsJson = reader.GetString(7),
            StepsJson = reader.GetString(8),
            PostconditionsJson = reader.GetString(9),
            RecoveryPathsJson = reader.GetString(10),
            EvidenceRefsJson = reader.GetString(11),
            NegativePatternsJson = reader.GetString(12),
            Confidence = reader.GetDouble(13),
            SourceSummary = reader.GetString(14),
            EmbeddingJson = reader.GetString(15),
            ScoreBoost = reader.GetDouble(16),
            SessionId = reader.IsDBNull(17) ? null : reader.GetString(17),
            CreatedUtc = reader.GetString(18),
            SupersedesRowId = reader.IsDBNull(19) ? null : reader.GetInt64(19),
            RelationWeight = 0
        };
    }

    private async Task<IReadOnlyList<LearningFrameEvent>> ReadLearningEventsAsync(string sessionId, CancellationToken cancellationToken)
    {
        var items = new List<LearningFrameEvent>();
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT
                session_id,
                seq,
                captured_utc,
                evidence_path,
                frame_hash,
                hash_distance,
                activity_score,
                cursor_x,
                cursor_y,
                COALESCE(annotation, ''),
                metadata_json
            FROM learning_events
            WHERE session_id = $session_id
            ORDER BY seq ASC;
            """;
        command.Parameters.AddWithValue("$session_id", sessionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(new LearningFrameEvent
            {
                SessionId = reader.GetString(0),
                Sequence = reader.GetInt32(1),
                CapturedAt = DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
                EvidencePath = reader.GetString(3),
                FrameHash = reader.GetString(4),
                HashDistance = reader.GetDouble(5),
                ActivityScore = reader.GetDouble(6),
                CursorX = reader.GetDouble(7),
                CursorY = reader.GetDouble(8),
                Annotation = reader.GetString(9),
                MetadataJson = reader.GetString(10)
            });
        }

        return items;
    }

    private async Task<IReadOnlyList<string>> ReadAnnotationsAsync(string sessionId, CancellationToken cancellationToken)
    {
        var notes = new List<string>();
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT text
            FROM learning_annotations
            WHERE session_id = $session_id
            ORDER BY id ASC;
            """;
        command.Parameters.AddWithValue("$session_id", sessionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            notes.Add(reader.GetString(0));
        }

        return notes;
    }

    private async Task<float[]> CreateEmbeddingAsync(string text, CancellationToken cancellationToken)
    {
        var normalized = NormalizeForEmbedding(text);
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

    private static bool TryExtractMessageContent(string body, out string content)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("choices", out var choicesNode) || choicesNode.ValueKind != JsonValueKind.Array)
        {
            content = string.Empty;
            return false;
        }

        var choice = choicesNode.EnumerateArray().FirstOrDefault();
        if (choice.ValueKind != JsonValueKind.Object
            || !choice.TryGetProperty("message", out var messageNode)
            || messageNode.ValueKind != JsonValueKind.Object
            || !messageNode.TryGetProperty("content", out var contentNode))
        {
            content = string.Empty;
            return false;
        }

        if (contentNode.ValueKind == JsonValueKind.String)
        {
            content = contentNode.GetString() ?? string.Empty;
            return !string.IsNullOrWhiteSpace(content);
        }

        if (contentNode.ValueKind != JsonValueKind.Array)
        {
            content = string.Empty;
            return false;
        }

        var chunks = new List<string>();
        foreach (var chunk in contentNode.EnumerateArray())
        {
            if (chunk.ValueKind == JsonValueKind.String)
            {
                var text = chunk.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    chunks.Add(text.Trim());
                }

                continue;
            }

            if (chunk.ValueKind == JsonValueKind.Object
                && chunk.TryGetProperty("text", out var textNode)
                && textNode.ValueKind == JsonValueKind.String)
            {
                var text = textNode.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    chunks.Add(text.Trim());
                }
            }
        }

        content = string.Join(Environment.NewLine, chunks);
        return !string.IsNullOrWhiteSpace(content);
    }

    private static string StripMarkdownFences(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var lines = trimmed.Split('\n');
        if (lines.Length < 3)
        {
            return trimmed;
        }

        return string.Join('\n', lines.Skip(1).Take(lines.Length - 2)).Trim();
    }

    private ProceduralMemoryDocument MapToMemory(ProceduralMemoryRow row)
    {
        return new ProceduralMemoryDocument
        {
            MemoryId = row.MemoryId,
            Version = row.Version,
            Status = row.Status,
            TaskName = row.TaskName,
            AppContext = row.AppContext,
            IntentTags = DeserializeList(row.IntentTagsJson),
            Preconditions = DeserializeList(row.PreconditionsJson),
            Steps = DeserializeSteps(row.StepsJson),
            Postconditions = DeserializeList(row.PostconditionsJson),
            RecoveryPaths = DeserializeRecovery(row.RecoveryPathsJson),
            EvidenceRefs = DeserializeList(row.EvidenceRefsJson),
            NegativePatterns = DeserializeList(row.NegativePatternsJson),
            Confidence = Math.Clamp(row.Confidence, 0.0, 1.0),
            SourceSummary = row.SourceSummary,
            CreatedAt = DateTimeOffset.Parse(row.CreatedUtc, CultureInfo.InvariantCulture)
        };
    }

    private static IReadOnlyList<string> DeserializeList(string json)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<string[]>(json, SerializerOptions);
            return parsed?.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()).ToArray()
                   ?? Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static IReadOnlyList<ProceduralStep> DeserializeSteps(string json)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<ProceduralStep[]>(json, SerializerOptions);
            if (parsed is null)
            {
                return Array.Empty<ProceduralStep>();
            }

            return parsed
                .Where(step => step is not null && !string.IsNullOrWhiteSpace(step.Action))
                .OrderBy(step => step.Index)
                .ToArray();
        }
        catch
        {
            return Array.Empty<ProceduralStep>();
        }
    }

    private static IReadOnlyList<RecoveryPath> DeserializeRecovery(string json)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<RecoveryPath[]>(json, SerializerOptions);
            if (parsed is null)
            {
                return Array.Empty<RecoveryPath>();
            }

            return parsed
                .Where(path => path is not null && !string.IsNullOrWhiteSpace(path.Action))
                .ToArray();
        }
        catch
        {
            return Array.Empty<RecoveryPath>();
        }
    }

    private static string BuildEmbeddingInput(ProceduralMemoryDocument memory)
    {
        var builder = new StringBuilder();
        builder.Append(memory.TaskName).Append(' ');
        builder.Append(memory.AppContext).Append(' ');
        builder.Append(string.Join(' ', memory.IntentTags)).Append(' ');
        builder.Append(string.Join(' ', memory.Preconditions)).Append(' ');
        foreach (var step in memory.Steps.OrderBy(step => step.Index))
        {
            builder.Append(step.Action).Append(' ').Append(step.Target).Append(' ').Append(step.Confirmation).Append(' ');
        }

        builder.Append(string.Join(' ', memory.Postconditions)).Append(' ');
        builder.Append(string.Join(' ', memory.NegativePatterns)).Append(' ');
        builder.Append(memory.SourceSummary);
        return builder.ToString();
    }

    private static HashSet<string> Tokenize(string input)
    {
        return input
            .ToLowerInvariant()
            .Split(new[] { ' ', '\r', '\n', '\t', ',', '.', ';', ':', '!', '?', '/', '\\', '|', '-', '_' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.Length >= 3)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static double ComputeLexicalScore(HashSet<string> promptTokens, ProceduralMemoryDocument memory)
    {
        if (promptTokens.Count == 0)
        {
            return 0;
        }

        var docTokens = new HashSet<string>(StringComparer.Ordinal);
        AddTokens(docTokens, memory.TaskName);
        AddTokens(docTokens, memory.AppContext);
        foreach (var tag in memory.IntentTags)
        {
            AddTokens(docTokens, tag);
        }

        foreach (var step in memory.Steps)
        {
            AddTokens(docTokens, step.Action);
            AddTokens(docTokens, step.Target);
        }

        if (docTokens.Count == 0)
        {
            return 0;
        }

        var overlap = promptTokens.Count(token => docTokens.Contains(token));
        return overlap / (double)Math.Max(1, promptTokens.Count);
    }

    private static void AddTokens(ISet<string> target, string input)
    {
        foreach (var token in input
                     .ToLowerInvariant()
                     .Split(new[] { ' ', '\r', '\n', '\t', ',', '.', ';', ':', '!', '?', '/', '\\', '|', '-', '_' },
                         StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length >= 3)
            {
                target.Add(token);
            }
        }
    }

    private static IReadOnlyList<string> NormalizeTags(IReadOnlyList<string>? tags, LearningSessionInfo session)
    {
        if (tags is not null && tags.Count > 0)
        {
            return tags
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag.Trim().ToLowerInvariant())
                .Distinct()
                .Take(8)
                .ToArray();
        }

        return DeriveTags(session.TaskName, session.AppContext, Array.Empty<string>());
    }

    private static IReadOnlyList<string> DeriveTags(string taskName, string appContext, IReadOnlyList<string> notes)
    {
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddDerivedTags(tags, taskName);
        AddDerivedTags(tags, appContext);
        foreach (var note in notes.Take(5))
        {
            AddDerivedTags(tags, note);
        }

        if (tags.Count == 0)
        {
            tags.Add("procedural");
            tags.Add("desktop");
        }

        return tags.Select(tag => tag.ToLowerInvariant()).Take(10).ToArray();
    }

    private static void AddDerivedTags(ISet<string> target, string source)
    {
        foreach (var token in source
                     .Split(new[] { ' ', '\r', '\n', '\t', ',', '.', ';', ':', '-', '_' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                     .Where(token => token.Length >= 4))
        {
            target.Add(token.ToLowerInvariant());
        }
    }

    private static IReadOnlyList<string> NormalizeList(IReadOnlyList<string>? source, string fallback)
    {
        if (source is not null)
        {
            var clean = source
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item.Trim())
                .Distinct()
                .Take(12)
                .ToArray();
            if (clean.Length > 0)
            {
                return clean;
            }
        }

        return new[] { fallback };
    }

    private static IReadOnlyList<RecoveryPath> NormalizeRecovery(IReadOnlyList<ModelSynthesisRecovery>? source)
    {
        if (source is null || source.Count == 0)
        {
            return new[]
            {
                new RecoveryPath
                {
                    Trigger = "Falha de confirmacao visual",
                    Action = "Revalidar foco da janela, ajustar alvo e repetir o passo anterior."
                }
            };
        }

        return source
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Action))
            .Select(item => new RecoveryPath
            {
                Trigger = NormalizeText(item.Trigger, "Falha de execucao"),
                Action = NormalizeText(item.Action, "Repetir passo com validacao visual")
            })
            .Take(8)
            .ToArray();
    }

    private static string NormalizeText(string? value, string fallback)
    {
        var text = value?.Trim();
        return string.IsNullOrWhiteSpace(text) ? fallback : text;
    }

    private static string NormalizeForEmbedding(string text)
    {
        return string.Join(
            ' ',
            (text ?? string.Empty)
            .Trim()
            .ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static float[] DeserializeEmbedding(string json)
    {
        try
        {
            var vector = JsonSerializer.Deserialize<float[]>(json, SerializerOptions);
            return vector is { Length: > 0 } ? vector : Array.Empty<float>();
        }
        catch
        {
            return Array.Empty<float>();
        }
    }

    private static float[] HashedEmbedding(string normalizedText)
    {
        const int dimensions = 256;
        var vector = new float[dimensions];
        var tokens = normalizedText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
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
            return 0;
        }

        var len = Math.Min(left.Length, right.Length);
        double dot = 0;
        for (var i = 0; i < len; i++)
        {
            dot += left[i] * right[i];
        }

        return dot;
    }

    private void EnsureLearningEnabled()
    {
        if (!_options.LearningEnabled)
        {
            throw new InvalidOperationException("Learning mode desativado na configuracao.");
        }
    }

    private sealed class ProceduralMemoryRow
    {
        public long Id { get; set; }
        public required string MemoryId { get; init; }
        public required int Version { get; init; }
        public required string Status { get; init; }
        public required string TaskName { get; init; }
        public required string AppContext { get; init; }
        public required string IntentTagsJson { get; init; }
        public required string PreconditionsJson { get; init; }
        public required string StepsJson { get; init; }
        public required string PostconditionsJson { get; init; }
        public required string RecoveryPathsJson { get; init; }
        public required string EvidenceRefsJson { get; init; }
        public required string NegativePatternsJson { get; init; }
        public required double Confidence { get; init; }
        public required string SourceSummary { get; init; }
        public required string EmbeddingJson { get; init; }
        public required double ScoreBoost { get; init; }
        public required string CreatedUtc { get; init; }
        public required double RelationWeight { get; init; }
        public string? SessionId { get; init; }
        public long? SupersedesRowId { get; init; }
    }

    private sealed class ModelSynthesisResponse
    {
        public string TaskName { get; set; } = string.Empty;
        public string AppContext { get; set; } = string.Empty;
        public List<string>? IntentTags { get; set; }
        public List<string>? Preconditions { get; set; }
        public List<ModelSynthesisStep>? Steps { get; set; }
        public List<string>? Postconditions { get; set; }
        public List<ModelSynthesisRecovery>? RecoveryPaths { get; set; }
        public List<string>? NegativePatterns { get; set; }
        public double Confidence { get; set; }
        public string SourceSummary { get; set; } = string.Empty;
    }

    private sealed class ModelSynthesisStep
    {
        public int Index { get; set; }
        public string Action { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public string Confirmation { get; set; } = string.Empty;
    }

    private sealed class ModelSynthesisRecovery
    {
        public string Trigger { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}
