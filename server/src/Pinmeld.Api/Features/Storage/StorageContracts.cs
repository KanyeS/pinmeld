using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Media;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Storage;

/// <param name="UsedBytes">What's stored, against <paramref name="LimitBytes"/>.</param>
/// <param name="LimitBytes">The cap that applies; null for none.</param>
public sealed record StorageUsageResponse(long UsedBytes, long? LimitBytes, int Percent, int WarnPercent);

/// <param name="Id">videos, captures, board-images, screenshots, history, trash, unattached, or docs (current docs, which can't be deleted here).</param>
public sealed record StorageCategoryResponse(string Id, string Label, string Description, long Bytes, int Count, bool Deletable);

/// <param name="OwnLimitBytes">Its own cap, if an administrator set one.</param>
/// <param name="LimitBytes">The cap that applies: its own, or the default for organisations.</param>
public sealed record StorageOrganizationResponse(Guid Id, string Name, long FileBytes, long DatabaseBytes, long? OwnLimitBytes, long? LimitBytes, int Percent);

public sealed record StorageProductResponse(Guid Id, string Name, long Bytes);

/// <param name="FromAdmin">Whether an administrator saved these, or they come from the server's configuration.</param>
public sealed record StorageLimitsResponse(long? TotalBytes, long? DefaultOrgBytes, int WarnPercent, bool FromAdmin);

/// <summary>What's stored, where, and the caps on it.</summary>
/// <param name="DatabaseFileBytes">For the whole server only: the database file on disk. Space freed in it is reused rather than given back.</param>
/// <param name="Backend">Where files are kept: s3 or disk.</param>
/// <param name="Organizations">For the whole server only: each organisation's share.</param>
/// <param name="Products">For one organisation: what its products' comments take.</param>
/// <param name="Limits">For the whole server only: the caps an administrator can change.</param>
public sealed record StorageOverviewResponse(
    StorageUsageResponse Usage, long FileBytes, long DatabaseBytes, long? DatabaseFileBytes, [property: AllowedValues("s3", "disk")] string Backend,
    List<StorageCategoryResponse> Categories, List<StorageOrganizationResponse> Organizations, List<StorageProductResponse> Products, StorageLimitsResponse? Limits);

/// <summary>Something that can be deleted to free space.</summary>
/// <param name="Id">What to send to preview and delete, e.g. <c>file:…</c>, <c>history:…</c>, <c>trash-doc:…</c>.</param>
/// <param name="Title">What it is, for people: the comment's text, or the doc's or board's title.</param>
/// <param name="Detail">More about it: the page a comment is on, or how many versions a doc's history has.</param>
/// <param name="Size">The bytes deleting it frees.</param>
/// <param name="At">When it was made (for trash: when it was deleted).</param>
/// <param name="AnnotationId">The comment it belongs to, for a link.</param>
/// <param name="DocId">The doc or board it belongs to, for a link.</param>
public sealed record StorageItemResponse(
    string Id, string Category, string Title, string? Detail, long Size, DateTime At, Guid? OrganizationId, string? OrganizationName, string? By,
    Guid? AnnotationId, Guid? DocId, string? DocKind, Guid? ProjectId);

/// <param name="NextOffset">Where the next page starts; null on the last.</param>
public sealed record StorageItemsResponse(List<StorageItemResponse> Items, int Total, int? NextOffset);

/// <param name="ItemIds">Items' <see cref="StorageItemResponse.Id"/>s, at most 500.</param>
public sealed record StoragePreviewRequest(IReadOnlyList<string> ItemIds);

/// <param name="ConfirmToken">From the preview: the delete goes ahead only if what would be deleted is still exactly what it showed.</param>
public sealed record StorageDeleteRequest(IReadOnlyList<string> ItemIds, string ConfirmToken);

/// <summary>What deleting would do, before anything is deleted.</summary>
/// <param name="Items">Everything that would go, including what goes with it (a recording's preview still).</param>
/// <param name="Consequences">What people will notice, in plain sentences.</param>
/// <param name="ConfirmToken">Send back to delete, within 10 minutes.</param>
public sealed record StoragePreviewResponse(long BytesFreed, List<StorageItemResponse> Items, List<string> Consequences, string ConfirmToken);

public sealed record StorageDeletedResponse(int Deleted, long BytesFreed);

/// <summary>Which storage: one organisation's, or (null) the whole server's.</summary>
internal readonly record struct StorageScope(Guid? OrganizationId);

internal static class StorageCategories
{
    public const string Videos = "videos";
    public const string Captures = "captures";
    public const string BoardImages = "board-images";
    public const string UnusedPictures = "unused-pictures";
    public const string Screenshots = "screenshots";
    public const string History = "history";
    public const string Trash = "trash";
    public const string Unattached = "unattached";
    public const string Docs = "docs";
    public const string Sites = "sites";
    public const string FigmaFrames = "figma";
    public const string SiteMapScreenshots = "sitemap-screenshots";

    public static string[] FileKinds(string category) => category switch
    {
        Videos => [StoredObjectKinds.CommentVideo, StoredObjectKinds.DocVideo],
        Captures => [StoredObjectKinds.CommentFullPage, StoredObjectKinds.CommentThumbnail],
        BoardImages => [StoredObjectKinds.BoardImage, StoredObjectKinds.DocImage],
        Unattached => [StoredObjectKinds.Unattached],
        Sites => [StoredObjectKinds.SiteFile],
        FigmaFrames => [StoredObjectKinds.FigmaFrame],
        SiteMapScreenshots => [StoredObjectKinds.SiteMapScreenshot],
        _ => [],
    };

    public static string Of(string kind) => kind switch
    {
        StoredObjectKinds.CommentVideo or StoredObjectKinds.DocVideo => Videos,
        StoredObjectKinds.BoardImage or StoredObjectKinds.DocImage => BoardImages,
        StoredObjectKinds.Unattached => Unattached,
        StoredObjectKinds.SiteFile => Sites,
        StoredObjectKinds.FigmaFrame => FigmaFrames,
        StoredObjectKinds.SiteMapScreenshot => SiteMapScreenshots,
        _ => Captures,
    };
}
