namespace Scriblucent.Models;

internal interface IDashboardGroupMetadata
{
    Guid GroupId { get; }
    string Name { get; set; }
    string BackgroundColor { get; }
    int? SortOrder { get; }
    int NameVersion { get; set; }
}
