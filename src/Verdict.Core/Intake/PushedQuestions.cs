using System.Text.Json;
using Verdict.Core.Identity;
using Verdict.Core.Messages;

namespace Verdict.Core.Intake;

/// <summary>The file format of a question pushed from Context into the desktop's <c>intake/</c> folder
/// (docs/intake.md): <c>{"version":1,"question","note","questionKey","options":[{"title","pros":[],"cons":[]}]}</c>,
/// at most <see cref="MaxFileBytes"/>. <see cref="Read"/> is strict: any other shape, a blank question or option
/// title, more than 10 options, more than 20 pros or cons on an option, a pro or con that is blank, longer than 500
/// characters or holds a control character, or a note or key <see cref="ContextSource"/> refuses throws
/// <see cref="IdentityException"/> with <see cref="Error"/>. No file access here: the desktop reads the
/// folder.</summary>
public static class PushedQuestions
{
    public const string Error = "The pushed question is not valid.";

    /// <summary>The folder in the data folder that Context writes to.</summary>
    public const string FolderName = "intake";

    public const int MaxFileBytes = 65536;

    public const int MaxOptions = 10;

    public const int MaxLines = 20;

    public const int MaxLineLength = 500;

    private const int Version = 1;

    private const int MaxNameStemLength = 64;

    /// <summary>True for <c>[A-Za-z0-9_-]{1,64}.json</c>: the only names the desktop reads (Context writes
    /// <c>&lt;id&gt;.tmp</c> and renames it).</summary>
    public static bool IsFileName(string? name)
    {
        const string Extension = ".json";
        if (name is null || !name.EndsWith(Extension, StringComparison.Ordinal))
        {
            return false;
        }

        string stem = name[..^Extension.Length];
        if (stem.Length == 0 || stem.Length > MaxNameStemLength)
        {
            return false;
        }

        foreach (char c in stem)
        {
            if (!(c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The question as file bytes (UTF-8 JSON). It is written as given; <see cref="Read"/> checks
    /// it.</summary>
    public static byte[] Write(PushedQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", Version);
            writer.WriteString("question", question.Question);
            writer.WriteString("note", question.Source.Note);
            writer.WriteString("questionKey", question.Source.QuestionKey);
            writer.WriteStartArray("options");
            foreach (PushedOption option in question.Options)
            {
                writer.WriteStartObject();
                writer.WriteString("title", option.Title);
                StrictJson.WriteStrings(writer, "pros", option.Pros);
                StrictJson.WriteStrings(writer, "cons", option.Cons);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Reads a pushed question strictly; see the class summary for what is refused.</summary>
    public static PushedQuestion Read(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > MaxFileBytes)
        {
            throw new IdentityException(Error);
        }

        return StrictJson.Parse(bytes, Error, root =>
        {
            StrictJson json = StrictJson.Object(root, Error, "version", "question", "note", "questionKey", "options");
            if (json.Long("version") != Version)
            {
                throw new IdentityException(Error);
            }

            string question = json.String("question");
            if (string.IsNullOrWhiteSpace(question))
            {
                throw new IdentityException(Error);
            }

            // ContextSource refuses a bad note or key with ArgumentException, which Parse turns into Error.
            ContextSource source = new(json.String("note"), json.String("questionKey"));
            IReadOnlyList<JsonElement> items = json.Array("options");
            if (items.Count > MaxOptions)
            {
                throw new IdentityException(Error);
            }

            List<PushedOption> options = [];
            foreach (JsonElement item in items)
            {
                StrictJson option = StrictJson.Object(item, Error, "title", "pros", "cons");
                string title = option.String("title");
                if (string.IsNullOrWhiteSpace(title))
                {
                    throw new IdentityException(Error);
                }

                options.Add(new PushedOption(title, Lines(option, "pros"), Lines(option, "cons")));
            }

            return new PushedQuestion(question, source, options);
        });
    }

    /// <summary>Pros or cons: at most 20, each one line of 1 to 500 characters (so the Propose form can join them with
    /// newlines and split them again).</summary>
    private static IReadOnlyList<string> Lines(StrictJson option, string name)
    {
        IReadOnlyList<string> lines = option.Strings(name);
        if (lines.Count > MaxLines
            || lines.Any(line => string.IsNullOrWhiteSpace(line)
                || line.Length > MaxLineLength
                || line.Any(char.IsControl)))
        {
            throw new IdentityException(Error);
        }

        return lines;
    }
}
