using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inkstone.Core.Models;

namespace Inkstone.Core.Services;

public static class ProjectConsistencyService
{
    public static string ComputeFingerprint(
        ProjectDocument project,
        IReadOnlyList<KnowledgeEntry>? knowledgeEntries = null)
    {
        var availableKnowledge = knowledgeEntries ?? project.KnowledgeEntries;
        var source = new
        {
            project.Title,
            project.Premise,
            Volumes = project.Volumes.Select(volume => new { volume.Id, volume.Title }),
            Chapters = project.Chapters.Select(chapter => new
            {
                chapter.Id,
                chapter.VolumeId,
                chapter.Title,
                chapter.Content,
                chapter.Note,
            }),
            Outline = project.Outline.Select(beat => new
            {
                beat.Id,
                beat.Stage,
                beat.Title,
                beat.Description,
            }),
            Knowledge = availableKnowledge.Select(entry => new
            {
                entry.Id,
                entry.Type,
                entry.Name,
                entry.Summary,
                entry.Aliases,
                entry.Tags,
                entry.CustomFields,
                entry.Notes,
                entry.RelatedChapterIds,
            }),
        };
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(source, ProjectStorage.JsonOptions)));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static bool IsStale(
        ProjectDocument project,
        IReadOnlyList<KnowledgeEntry>? knowledgeEntries = null) =>
        project.LastConsistencyReport is not null
        && !string.Equals(
            project.LastConsistencyReport.SourceFingerprint,
            ComputeFingerprint(project, knowledgeEntries),
            StringComparison.OrdinalIgnoreCase);
}
