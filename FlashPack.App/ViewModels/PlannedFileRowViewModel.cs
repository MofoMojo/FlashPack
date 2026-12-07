using FlashPack.Core.Models;

namespace FlashPack.App.ViewModels;

public sealed class PlannedFileRowViewModel
{
    public PlannedFileRowViewModel(PlannedFile planned)
    {
        Planned = planned;
    }

    public PlannedFile Planned { get; }
    public string FileName => Planned.File.FileName;
    public string RelativeFolder => Planned.File.RelativeFolder;
    public string Extension => Planned.File.Extension;
    public long SizeBytes => Planned.File.SizeBytes;
    public string FormattedSize => ByteSizeFormatter.Format(Planned.File.SizeBytes);
    public SelectionReason Reason => Planned.Reason;

    public string ReasonBadge => Planned.Reason switch
    {
        SelectionReason.MustInclude => "MUST",
        SelectionReason.AssortmentRandom => "RANDOM",
        SelectionReason.SpaceOptimizerFill => "SPACE FILL",
        _ => "AUTO"
    };

    public string BadgeColor => Planned.Reason switch
    {
        SelectionReason.MustInclude => "#D97706",
        SelectionReason.AssortmentRandom => "#2563EB",
        SelectionReason.SpaceOptimizerFill => "#059669",
        _ => "#4B5563"
    };
}
