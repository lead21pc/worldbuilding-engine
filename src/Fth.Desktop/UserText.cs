using Fth.Core;

namespace Fth.Desktop;

internal static class UserText
{
    internal const string Title = "Worldbuilding Engine";

    internal const string SetupHeading = "Chọn thư mục lore";
    internal const string SetupExplanation = "Ứng dụng chỉ đọc các tệp trong thư mục này, không sửa tệp nào.";
    internal const string ConsentText = "Khi bạn hỏi, câu hỏi, cuộc trò chuyện và phần lore và control cần cho câu trả lời sẽ được gửi tới Anthropic "
        + "qua Claude CLI trên máy này, bằng tài khoản bạn đã đăng nhập. Bạn chỉ cần đồng ý một lần.";
    internal const string ChooseFolder = "Chọn thư mục…";
    internal const string NoFolder = "Chưa chọn thư mục";
    internal const string ConsentButton = "Đồng ý và mở";
    internal const string OpenButton = "Mở";
    internal const string ChangeFolder = "Đổi thư mục lore";

    internal const string NewTask = "Cuộc mới";
    internal const string NewTaskHeading = "Cuộc mới: viết câu hỏi ở ô bên dưới.";
    internal const string TaskListLabel = "Danh sách cuộc trò chuyện";
    internal const string You = "Bạn";
    internal const string Unverified = "Chưa kiểm chứng";
    internal const string InputsChanged = "Nguồn đã đổi sau khi có câu trả lời này. Hãy hỏi lại nếu cần kết luận mới.";
    internal const string NoSources = "Không dùng nguồn nào";

    internal const string GapHeading = "Cần bạn quyết định";
    internal const string AnswerGap = "Gửi quyết định";
    internal const string GapAnswerLabel = "Câu trả lời của bạn";
    internal const string CanonHeading = "Chờ bạn xác nhận canon";
    internal const string CanonExplanation = "Bạn có thể sửa nội dung trước khi xác nhận. Canon chỉ áp dụng trong cuộc này; tệp lore không bị sửa.";
    internal const string CanonLabel = "Nội dung canon";
    internal const string ConfirmCanon = "Xác nhận canon";
    internal const string Discard = "Bỏ";
    internal const string ProposalHeading = "Model đề xuất";
    internal const string ProposalExplanation = "Nhận đề xuất nghĩa là cho phép dùng nó trong cuộc này. Nó không thành canon.";
    internal const string AcceptProposal = "Nhận";
    internal const string RejectProposal = "Bác";

    internal const string ComposerLabel = "Ô viết câu hỏi";
    internal const string ComposerHint = "Ctrl+Enter để gửi. Muốn chốt canon, viết dòng cuối: Thông tin này là [canon]";
    internal const string Send = "Gửi";
    internal const string Stop = "Dừng";
    internal const string Continue = "Tiếp tục";
    internal const string AllowHistory = "Cho đọc lịch sử ở lượt này";
    internal const string ModelLabel = "Model";
    internal const string OperationLabel = "Kiểu câu hỏi";
    internal const string Discussion = "Thảo luận";
    internal const string CurrentLore = "Tra cứu lore hiện hành";
    internal const string EmptyRequest = "Hãy viết câu hỏi trước khi gửi.";
    internal const string EmptyAnswer = "Hãy viết nội dung trước.";
    internal const string BusyElsewhere = "Model đang làm một cuộc khác. Hãy đợi hoặc dừng cuộc đó trước.";

    internal static string DescribeModel(string model) => model switch
    {
        "claude-opus-5-6" => "Opus 5.6",
        "claude-haiku-5-5" => "Haiku 5.5",
        _ => model
    };

    internal static string DescribePrivateControls(IReadOnlyList<string> ids) => "Control riêng: " + string.Join(", ", ids);

    internal static string DescribeSources(int count) => $"Nguồn đã dùng ({count})";

    internal static string DescribeProgress(int steps) => steps == 0 ? "Model đang làm việc…" : $"Model đang làm việc… đã xong {steps} bước";

    internal static string DescribeShortStatus(TaskState state, bool running) => running ? "Đang chạy" : state.Execution switch
    {
        Execution.DONE => "Đã trả lời",
        Execution.WAITING_USER => "Chờ bạn quyết định",
        _ => "Còn dở"
    };

    internal static string DescribeStatus(TaskState state) => state.Execution switch
    {
        Execution.DONE => "",
        Execution.WAITING_USER => "Model cần bạn quyết định trước. Trả lời thẻ câu hỏi rồi bấm Tiếp tục.",
        Execution.INTERRUPTED => "Lần trước ứng dụng tắt khi model đang làm. Câu hỏi của bạn vẫn còn; bấm Tiếp tục để làm tiếp.",
        Execution.PAUSED => DescribePause(state.PauseReason),
        _ => "Lượt này chưa chạy xong. Bấm Tiếp tục để làm tiếp."
    };

    private static string DescribePause(string reason)
    {
        var parts = reason.Split(':', 3);
        return parts[0] switch
        {
            "cancelled" => "Bạn đã dừng lượt này. Bấm Tiếp tục để làm tiếp.",
            "budget" => "Model đã làm quá nhiều bước mà chưa xong. Bấm Tiếp tục, hoặc chia nhỏ câu hỏi.",
            "no_progress" => "Model lặp lại mà không tiến thêm. Bấm Tiếp tục, hoặc hỏi rõ hơn.",
            "replies_rejected" when parts[1] == nameof(ErrorCode.BUDGET_EXCEEDED) => DescribeError(ErrorCode.BUDGET_EXCEEDED),
            "replies_rejected" => "Model trả lời sai cách nhiều lần nên lượt này dừng lại. Bấm Tiếp tục, hoặc chọn model mạnh hơn.",
            "model" when Enum.TryParse<ModelError>(parts[1], out var error) => DescribeError(error, parts.ElementAtOrDefault(2) ?? ""),
            "host" when Enum.TryParse<ErrorCode>(parts[1], out var error) => DescribeError(error),
            _ => "Lượt này đang tạm dừng. Bấm Tiếp tục để làm tiếp."
        };
    }

    internal static string DescribeError(Exception exception) => exception switch
    {
        ModelException failure => DescribeError(failure.Error, failure.Detail),
        CoreException { Code: ErrorCode.PRIVATE_CONTROLS_INVALID } failure => $"Control riêng bị lỗi ở \"{failure.Parameter}\". "
            + $"Hãy sửa trong thư mục {AppSettings.ControlsPath} rồi mở lại. Ứng dụng chưa mở lore để tránh trả lời khi thiếu bước kiểm.",
        CoreException failure => DescribeError(failure.Code),
        UnauthorizedAccessException => "Không có quyền mở thư mục hoặc tệp này.",
        IOException => "Không đọc hoặc ghi được tệp. Hãy kiểm tra ổ đĩa và thư mục.",
        _ => "Có lỗi ngoài dự kiến: " + exception.Message
    };

    internal static string DescribeError(ModelError error, string detail) => error switch
    {
        ModelError.CLI_MISSING => "Không tìm thấy Claude CLI. Hãy cài Claude Code, mở lại ứng dụng rồi bấm Tiếp tục.",
        ModelError.LOGIN_REQUIRED => "Claude CLI chưa đăng nhập. Mở cửa sổ lệnh, chạy claude, đăng nhập rồi bấm Tiếp tục.",
        ModelError.USAGE_LIMIT => "Tài khoản Claude đã hết hạn mức. Đợi hạn mức mở lại hoặc đổi model, rồi bấm Tiếp tục.",
        ModelError.NOT_ISOLATED => "Claude CLI mở kèm công cụ ngoài ý muốn nên ứng dụng đã dừng để bảo vệ lore. Hãy cập nhật Claude CLI.",
        ModelError.CONTEXT_COMPACTED => "Cuộc này quá dài nên Claude CLI đã tự rút gọn. Ứng dụng dừng để không mất chi tiết. Hãy mở cuộc mới.",
        ModelError.CONTEXT_FULL => "Cuộc này đã đầy sức chứa của model. Hãy mở cuộc mới với câu hỏi hẹp hơn. "
            + "Tiếp tục thường không giúp được và vẫn tốn hạn mức.",
        ModelError.TIMEOUT => "Model không phản hồi trong 5 phút. Kiểm tra mạng rồi bấm Tiếp tục.",
        _ when detail.Length > 0 => $"Claude CLI gặp lỗi: \"{detail}\". Có thể bấm Tiếp tục để thử lại.",
        _ => "Claude CLI gặp lỗi. Bấm Tiếp tục để thử lại."
    };

    internal static string DescribeError(ErrorCode error) => error switch
    {
        ErrorCode.READ_ONLY => "Cuộc trò chuyện đang ở chế độ chỉ đọc.",
        ErrorCode.CATALOG_INVALID or ErrorCode.SOURCE_UNAVAILABLE => "Không đọc được mục lục lore. Thư mục cần có tệp mục lục 00 đúng định dạng.",
        ErrorCode.HEADER_INVALID => "Một tệp lore thiếu phần đầu bắt buộc hoặc ghi sai mã.",
        ErrorCode.ISSUE_INVALID => "Tệp 92 (vấn đề còn mở) sai định dạng.",
        ErrorCode.PATH_INVALID or ErrorCode.PATH_LINK => "Thư mục hoặc đường dẫn tệp lore không hợp lệ.",
        ErrorCode.BUDGET_EXCEEDED => "Cuộc này đã vượt lượng nội dung gửi được một lần. Hãy mở cuộc mới với câu hỏi hẹp hơn.",
        ErrorCode.CONTROL_INVALID => "Cuộc này dùng một control không còn trong ứng dụng. Hãy khôi phục control đó rồi mở lại, hoặc mở cuộc mới.",
        ErrorCode.CANON_CONFIRMATION => "Nội dung canon đang trống hoặc đã được xử lý.",
        ErrorCode.STORE_CORRUPT or ErrorCode.BLOB_CORRUPT => "Kho lưu cuộc trò chuyện bị hỏng một phần.",
        _ => $"Không thực hiện được (mã {error})."
    };

    internal static string DescribeReadOnly(IReadOnlyList<Fault> diagnostics)
    {
        if (diagnostics.Any(fault => fault.Code == ErrorCode.STORE_MISSING) && diagnostics.All(fault => fault.Code != ErrorCode.READ_ONLY))
            return "Chỉ đọc: không thấy kho lưu cuộc trò chuyện của thư mục này. Ứng dụng không tự tạo kho mới để tránh che mất dữ liệu cũ.";
        if (diagnostics.Any(fault => fault.Code == ErrorCode.SCHEMA_UNKNOWN))
            return "Chỉ đọc: kho lưu được tạo bởi một phiên bản khác của ứng dụng.";
        if (diagnostics.Any(fault => fault.Code is ErrorCode.STORE_CORRUPT or ErrorCode.BLOB_CORRUPT))
            return "Chỉ đọc: kho lưu cuộc trò chuyện bị hỏng. Hãy sao lưu thư mục .feather-core trước khi làm gì thêm.";
        return "Chỉ đọc: thư mục lore này đang mở ở một cửa sổ khác.";
    }
}
