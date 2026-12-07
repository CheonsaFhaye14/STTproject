namespace STTproject.Features.Admin.ImportTemplate.DTOs;

public static class UomSynonymLimits
{
    public const int GroupNameMax = 50;
    public const int SpellingMax = 30;
}

// One group on the UOM synonyms page.
public sealed class UomSynonymGroupEditDto
{
    // 0 for a new group.
    public int UomSynonymGroupId { get; set; }

    // Client-side identity so Blazor keeps the right card when groups are added or removed.
    public Guid RowKey { get; set; } = Guid.NewGuid();

    public string GroupName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;

    // Loaded from the database; a mismatch on save means someone else changed the group.
    public int Version { get; set; } = 1;

    // Trimmed, lower-case, in the order they're tried.
    public List<string> Spellings { get; set; } = new();
}

// Everything the page edits at once: the groups of one scope (global, or one subdistributor).
public sealed class UomSynonymScopeDto
{
    // Null = global.
    public int? SubDistributorId { get; set; }

    public List<UomSynonymGroupEditDto> Groups { get; set; } = new();

    // Groups removed on the page.
    public List<int> DeletedGroupIds { get; set; } = new();

    // Read only, filled for a subdistributor scope: the global groups it can inherit.
    public List<UomSynonymGroupEditDto> GlobalGroups { get; set; } = new();

    // Subdistributor scope only: the global groups, or single spellings of them, it does not inherit.
    public List<UomSynonymExclusionDto> Exclusions { get; set; } = new();
}

// One opt-out.
public sealed record UomSynonymExclusionDto(int UomSynonymGroupId, string? Spelling = null);

public sealed class UomSynonymSaveResult
{
    public bool Success => Errors.Count == 0;
    public List<string> Errors { get; } = new();

    public static UomSynonymSaveResult Ok() => new();

    public static UomSynonymSaveResult Fail(IEnumerable<string> errors)
    {
        var result = new UomSynonymSaveResult();
        result.Errors.AddRange(errors);
        return result;
    }

    public static UomSynonymSaveResult Fail(params string[] errors) => Fail((IEnumerable<string>)errors);
}

// A subdistributor that differs from global: its own groups and its opt-outs.
public sealed record UomSynonymSubdSummaryDto(int SubDistributorId, int OwnGroups, int OptOuts)
{
    public int Changes => OwnGroups + OptOuts;
}