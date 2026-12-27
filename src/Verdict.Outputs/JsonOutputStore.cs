using System.Text.Json;
using System.Text.Json.Serialization;
using Verdict.Core;
using Verdict.Core.Outputs;

namespace Verdict.Outputs;

/// <summary>
/// An output store in one JSON file, so pending items (with their records) survive a restart. Every change rewrites
/// the file: written to a new temp file with a random name next to it, then renamed over it. A record written before
/// rounds existed (no <c>round</c>, <c>supersedes</c>) reads as round 1, superseding nothing.
/// </summary>
public sealed class JsonOutputStore : IOutputStore
{
    public const string Unreadable = "The output queue file cannot be read.";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string path;
    private readonly InMemoryOutputStore items = new();
    private readonly Lock gate = new();

    public JsonOutputStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        this.path = Path.GetFullPath(path);
        if (File.Exists(this.path))
        {
            foreach (OutputItem item in Load(this.path))
            {
                items.Add(item);
            }
        }
    }

    public void Add(OutputItem item)
    {
        lock (gate)
        {
            items.Add(item);
            Save();
        }
    }

    public OutputItem? Find(string channelName, string publicationId)
    {
        return items.Find(channelName, publicationId);
    }

    public IReadOnlyList<OutputItem> Due(DateTimeOffset now)
    {
        return items.Due(now);
    }

    public IReadOnlyList<OutputItem> All()
    {
        return items.All();
    }

    public void Update(OutputItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (gate)
        {
            Save();
        }
    }

    private static List<OutputItem> Load(string file)
    {
        try
        {
            StoreFile? stored = JsonSerializer.Deserialize<StoreFile>(File.ReadAllText(file), Options);
            if (stored?.Items is null)
            {
                throw new InvalidDataException(Unreadable);
            }

            return stored.Items.Select(ToItem).ToList();
        }
        catch (JsonException)
        {
            throw new InvalidDataException(Unreadable);
        }
        catch (ArgumentException)
        {
            throw new InvalidDataException(Unreadable);
        }
        catch (NullReferenceException)
        {
            throw new InvalidDataException(Unreadable);
        }
    }

    private void Save()
    {
        StoreFile stored = new() { Items = items.All().Select(FromItem).ToList() };
        string? folder = Path.GetDirectoryName(path);
        if (folder is not null)
        {
            Directory.CreateDirectory(folder);
        }

        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        FileStreamOptions create = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        using (StreamWriter writer = new(temp, new System.Text.UTF8Encoding(false), create))
        {
            writer.Write(JsonSerializer.Serialize(stored, Options));
        }

        File.Move(temp, path, overwrite: true);
    }

    private static StoredItem FromItem(OutputItem item)
    {
        DecisionRecord record = item.Record;
        return new StoredItem
        {
            Channel = item.ChannelName,
            CreatedAt = item.CreatedAt,
            State = item.State,
            Attempts = item.Attempts,
            NextAttemptAt = item.NextAttemptAt,
            LastError = item.LastError,
            LastAttemptAt = item.LastAttemptAt,
            Record = new StoredRecord
            {
                Id = record.Id,
                Asker = record.Asker.Value,
                Question = record.Question,
                Context = record.Context,
                Options = record.Options.Select(option => new StoredOption
                {
                    Id = option.Id,
                    Title = option.Title,
                    Pros = option.Pros.ToList(),
                    Cons = option.Cons.ToList(),
                }).ToList(),
                Recommendation = record.Recommendation,
                Deciders = record.Deciders.Select(decider => decider.Value).ToList(),
                Consulted = record.Consulted.Select(person => person.Value).ToList(),
                Rule = record.Rule,
                Verdicts = record.Verdicts.Select(verdict => new StoredVerdict
                {
                    Decider = verdict.Decider.Value,
                    OptionId = verdict.OptionId,
                    At = verdict.At,
                    Reason = verdict.Reason,
                }).ToList(),
                DecidedOptionId = record.DecidedOption.Id,
                DecidedAt = record.DecidedAt,
                ContextSource = record.ContextSource is null
                    ? null
                    : new StoredContextSource
                    {
                        Note = record.ContextSource.Note,
                        Question = record.ContextSource.QuestionKey,
                    },
                Round = record.Round,
                Supersedes = record.Supersedes is null
                    ? null
                    : new StoredRef { Id = record.Supersedes.RequestId, Round = record.Supersedes.Round },
            },
        };
    }

    private static OutputItem ToItem(StoredItem stored)
    {
        StoredRecord r = stored.Record ?? throw new InvalidDataException(Unreadable);
        DecisionRecord record = new(
            r.Id!,
            new ParticipantId(r.Asker!),
            r.Question!,
            r.Context!,
            r.Options!.Select(option => new DecisionOption(option.Id!, option.Title!, option.Pros!, option.Cons!)),
            r.Recommendation,
            r.Deciders!.Select(decider => new ParticipantId(decider)),
            r.Consulted!.Select(person => new ParticipantId(person)),
            r.Rule,
            r.Verdicts!.Select(verdict => new Core.Verdict(
                new ParticipantId(verdict.Decider!),
                verdict.OptionId!,
                verdict.At,
                verdict.Reason)),
            r.DecidedOptionId!,
            r.DecidedAt,
            r.ContextSource is null ? null : new ContextSource(r.ContextSource.Note!, r.ContextSource.Question!),
            r.Round ?? 1,
            r.Supersedes is null ? null : new DecisionRef(r.Supersedes.Id!, r.Supersedes.Round));
        return new OutputItem(
            stored.Channel!,
            record,
            stored.CreatedAt,
            stored.State,
            stored.Attempts,
            stored.NextAttemptAt,
            stored.LastError,
            stored.LastAttemptAt);
    }

    private sealed class StoreFile
    {
        public int Version { get; set; } = 1;

        public List<StoredItem>? Items { get; set; }
    }

    private sealed class StoredItem
    {
        public string? Channel { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public OutputState State { get; set; }

        public int Attempts { get; set; }

        public DateTimeOffset NextAttemptAt { get; set; }

        public string? LastError { get; set; }

        public DateTimeOffset? LastAttemptAt { get; set; }

        public StoredRecord? Record { get; set; }
    }

    private sealed class StoredRecord
    {
        public string? Id { get; set; }

        public string? Asker { get; set; }

        public string? Question { get; set; }

        public string? Context { get; set; }

        public List<StoredOption>? Options { get; set; }

        public string? Recommendation { get; set; }

        public List<string>? Deciders { get; set; }

        public List<string>? Consulted { get; set; }

        public DecisionRule Rule { get; set; }

        public List<StoredVerdict>? Verdicts { get; set; }

        public string? DecidedOptionId { get; set; }

        public DateTimeOffset DecidedAt { get; set; }

        public StoredContextSource? ContextSource { get; set; }

        /// <summary>Null in a file written before rounds existed: round 1.</summary>
        public int? Round { get; set; }

        public StoredRef? Supersedes { get; set; }
    }

    private sealed class StoredRef
    {
        public string? Id { get; set; }

        public int Round { get; set; }
    }

    private sealed class StoredContextSource
    {
        public string? Note { get; set; }

        public string? Question { get; set; }
    }

    private sealed class StoredOption
    {
        public string? Id { get; set; }

        public string? Title { get; set; }

        public List<string>? Pros { get; set; }

        public List<string>? Cons { get; set; }
    }

    private sealed class StoredVerdict
    {
        public string? Decider { get; set; }

        public string? OptionId { get; set; }

        public DateTimeOffset At { get; set; }

        public string? Reason { get; set; }
    }
}
