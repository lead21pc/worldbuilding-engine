namespace Fth.Core;

internal static class UserText
{
    internal const string HistoryMask = "[ẩn: viết khi có nguồn lịch sử, quyền đã hết]";

    internal const string OpenRequirementsHeading = "\n\nPhần còn mở:\n";

    internal static string DescribeOutcome(Requirement requirement) => requirement.Kind == RequirementKind.DECISION_GAP
        ? "chờ bạn quyết định" : requirement.Outcome == "UNAVAILABLE_ACKNOWLEDGED" ? "không đọc được nguồn" : "chưa xác lập";

    internal const string PendingPremisesHeading = "\n\nDựa trên giả định hoặc đề xuất chưa được nhận:\n";
}
