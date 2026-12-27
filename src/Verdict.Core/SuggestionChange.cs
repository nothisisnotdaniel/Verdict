namespace Verdict.Core;

/// <summary>What a participant's <see cref="Suggestion"/> changes: an option (add, drop, rename) or one pro or con of
/// an option (add, drop, change). An option change starts a new round when accepted; a pro or con change keeps the
/// round and its verdicts.</summary>
public enum SuggestionChange
{
    AddOption,
    DropOption,
    RenameOption,
    AddPro,
    DropPro,
    ChangePro,
    AddCon,
    DropCon,
    ChangeCon,
}
