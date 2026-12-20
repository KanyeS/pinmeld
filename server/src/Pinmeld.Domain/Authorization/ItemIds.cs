namespace Pinmeld.Domain.Authorization;

// Every id is a Guid, so nothing stops a doc's id being checked as if it were a product's. Where that decides who gets in
// (AccessService), each kind of id is a type of its own, and mixing them up doesn't compile. Say which kind a Guid is where
// it's passed: access.CheckDocAsync(docId.AsDoc(), …).

public readonly record struct OrganizationId(Guid Value);

/// <summary>A product's id (<c>Project</c> in code).</summary>
public readonly record struct ProductId(Guid Value);

public readonly record struct FeatureId(Guid Value);

public readonly record struct DocId(Guid Value);

public static class ItemIds
{
    public static OrganizationId AsOrganization(this Guid id) => new(id);

    public static ProductId AsProduct(this Guid id) => new(id);

    /// <summary>Null stays null: the organisation's General space.</summary>
    public static ProductId? AsProduct(this Guid? id) => id is { } value ? new ProductId(value) : null;

    public static FeatureId AsFeature(this Guid id) => new(id);

    public static FeatureId? AsFeature(this Guid? id) => id is { } value ? new FeatureId(value) : null;

    public static DocId AsDoc(this Guid id) => new(id);
}
