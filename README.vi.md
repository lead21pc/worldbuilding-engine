# Worldbuilding Engine

Ứng dụng máy tính để hỏi mô hình AI về lore của chính bạn, **mà không để nó âm thầm viết lại lore đó**.

Hình dung như SillyTavern, nhưng dành cho phần dựng thế giới thay vì nhập vai: tệp nằm trên máy bạn, dùng tài khoản AI của bạn, và phải tự lắp một chút.

> **Bản đầu, dành cho người thích mày mò.** Bạn cần quen dùng dòng lệnh, tự build từ mã nguồn và sửa tệp Markdown bằng tay. App mới được thử trên một máy Windows, chưa dùng cho dự án dài.

[English](README.md)

![Ứng dụng để câu chưa chốt cho người dùng quyết định](docs/screenshot.png)

## App làm gì

- **Chỉ bạn mới tạo được canon.** Viết dòng `Thông tin này là [canon]` ở cuối tin nhắn rồi bấm xác nhận trên thẻ hiện ra. Mô hình không có cách nào tự làm việc này.
- **Nguồn được giao trọn vẹn và liệt kê rõ.** Mô hình xin tệp nào, app đọc nguyên tệp đó và cho bạn thấy câu trả lời dựa vào đâu. Tệp đổi về sau thì câu trả lời được đánh dấu.
- **Câu chưa chốt thì vẫn để mở.** Việc nào thuộc quyền bạn quyết, app hỏi bạn thay vì tự bịa.
- **Có bước kiểm lập luận.** Tám bộ kiểm có sẵn (thể chế, kinh tế, chiến tranh, tín ngưỡng, nghề nghiệp, sinh tử…) được gọi khi chủ đề cần đến. Chúng là tệp Markdown tiếng Anh, bạn đọc và sửa được: xem [docs/controls.md](docs/controls.md). Bạn cũng thêm được bộ kiểm riêng trong `.feather-core/controls` mà không phải sửa mã.
- **Việc dở không mất.** Tắt app giữa chừng, mở lại rồi làm tiếp.
- **Không ghi vào tệp lore.** Bản này chỉ đọc.

Mọi câu trả lời đều mang nhãn "Chưa kiểm chứng". App biết chắc nguồn đã được giao, nhưng không biết mô hình có hiểu đúng không.

## Cần có

- Windows 10 hoặc 11. Linux và macOS chưa thử.
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Claude Code](https://code.claude.com/docs) đã cài và đăng nhập. App dùng đăng nhập và hạn mức của bạn, không hỏi khóa API.

## Chạy thử

```powershell
git clone https://github.com/lead21pc/worldbuilding-engine
cd worldbuilding-engine
dotnet run --project src/Fth.Desktop -c Release
```

Chọn thư mục `examples/sample-lore`, đồng ý gửi lore, rồi hỏi thử: *Hội đồng Muối có quyền đóng Cổng Triều không?*

## Dữ liệu nào rời máy

Câu hỏi, cuộc trò chuyện và các tệp lore mà mô hình xin sẽ được gửi tới Anthropic qua Claude Code. App chỉ gửi sau khi bạn đồng ý. App không có máy chủ riêng và không thu thập số liệu. Cuộc trò chuyện được lưu, không mã hóa, trong thư mục `.feather-core` ở thư mục người dùng.

## Dùng lore của bạn

Đây là phần còn thô: app vẫn đòi đúng cách đặt tên tệp của thế giới riêng mà nó được viết cho. Hãy chép `examples/sample-lore` rồi sửa. Bảng giải thích từng tệp và các giới hạn đã biết nằm trong [README tiếng Anh](README.md#bring-your-own-lore).

## Đóng góp

Xem [CONTRIBUTING.md](CONTRIBUTING.md) (tiếng Anh). Sửa một bộ kiểm chỉ cần sửa một tệp Markdown, không cần biết C#. Đừng gửi lore riêng tư lên đây.

## Giấy phép

[AGPL-3.0-only](LICENSE). Lore của bạn vẫn là của bạn. Dự án không liên kết với Anthropic.
