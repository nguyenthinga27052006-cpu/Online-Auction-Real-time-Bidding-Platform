# Hệ thống đấu giá trực tuyến

## Giai đoạn 2 — Auction.Api

Hiện trạng giai đoạn này gồm solution .NET 10, ASP.NET Core Minimal API, lưu dữ liệu PostgreSQL, tạo/tra cứu phiên đấu giá và gửi/tra cứu lượt trả giá. gRPC, RabbitMQ, SignalR, Scheduler, Dockerfile/Docker Compose và kết quả đấu giá thuộc các giai đoạn sau.

## Yêu cầu

- .NET SDK 10.0.404 trở lên trong nhánh .NET 10.
- PostgreSQL đang chạy và một database rỗng đã được tạo, ví dụ `online_auction`.

Từ PowerShell, đặt connection string rồi chạy API:

```powershell
$env:ConnectionStrings__AuctionDb = "Host=localhost;Port=5432;Database=online_auction;Username=<your-user>;Password=<your-password>"
dotnet run --project src\Auction.Api
```

Khi khởi động, ứng dụng áp dụng các EF Core migration đang chờ bằng `MigrateAsync`; database PostgreSQL phải tồn tại và truy cập được. Ứng dụng sẽ báo lỗi và dừng nếu thiếu connection string hoặc không kết nối được database. Cấu hình thật nên được cung cấp qua environment/user secrets, không ghi vào source.

Để xem các migration bằng local EF Core tool:

```powershell
dotnet tool restore
dotnet tool run dotnet-ef migrations list `
    --project src\Auction.Api `
    --startup-project src\Auction.Api
```

## Demo danh tính

Trong môi trường `Development`, `X-Demo-User` chọn một persona allowlist được cấu hình phía server:

- `organizer`: được tạo phiên.
- `bidder`: được gửi giá.

Ví dụ:

```powershell
$organizerHeaders = @{ "X-Demo-User" = "organizer" }
$start = (Get-Date).ToUniversalTime().AddMinutes(-1).ToString("o")
$end = (Get-Date).ToUniversalTime().AddMinutes(30).ToString("o")
$auctionBody = @{
    productName = "May anh"
    description = "Demo dau gia"
    startingPriceVnd = 1000000
    minimumIncrementVnd = 10000
    startAtUtc = $start
    endAtUtc = $end
} | ConvertTo-Json

$auction = Invoke-RestMethod `
    -Method Post `
    -Uri http://localhost:5097/auctions `
    -Headers $organizerHeaders `
    -ContentType "application/json" `
    -Body $auctionBody

$bidHeaders = @{
    "X-Demo-User" = "bidder"
    "Idempotency-Key" = [guid]::NewGuid().ToString()
}
$bidBody = @{ amountVnd = 1010000 } | ConvertTo-Json

Invoke-RestMethod `
    -Method Post `
    -Uri "http://localhost:5097/auctions/$($auction.id)/bids" `
    -Headers $bidHeaders `
    -ContentType "application/json" `
    -Body $bidBody
```

Demo identity chỉ hoạt động trong Development và không thay thế Authentication/Authorization cho môi trường triển khai thực tế. Client không thể chọn `BidderId`, `OrganizerId` hoặc role trong request body.

## API hiện có

| Method | Đường dẫn | Mục đích |
|---|---|---|
| `POST` | `/auctions` | Tạo phiên (yêu cầu persona Organizer). |
| `GET` | `/auctions` | Danh sách phiên; hỗ trợ `status`, `page`, `pageSize`. |
| `GET` | `/auctions/{id}` | Chi tiết phiên. |
| `POST` | `/auctions/{id}/bids` | Gửi giá (yêu cầu persona Bidder và `Idempotency-Key`). |
| `GET` | `/auctions/{id}/bids` | Lịch sử giá theo `BidSequence` tăng dần. |
| `GET` | `/health/live` | Kiểm tra tiến trình. |

Giá dùng số nguyên VND. Mức tăng tối thiểu null/0 được hiểu là 1 VND. Quyết định nhận giá diễn ra trong transaction PostgreSQL sau khi khóa dòng phiên; thời gian quyết định lấy từ PostgreSQL. Cùng Idempotency-Key và payload sẽ phát lại kết quả đã lưu; dùng lại key với payload khác trả `409`.

## Kiểm tra

```powershell
dotnet test OnlineAuctionSystem.sln --configuration Release
```

Các kiểm thử tự động bao phủ quy tắc giá, mức tăng tối thiểu và ánh xạ mô hình EF Core. Kiểm thử API tích hợp cần PostgreSQL đang chạy; cấu hình connection string, chạy API trong môi trường `Development`, rồi gọi các endpoint ở trên.

Có thể chạy PostgreSQL tạm bằng Docker để kiểm thử API. Container chỉ công bố cổng trên loopback và tự xóa khi dừng:

```powershell
$env:AUCTION_DB_TEST_PASSWORD = [guid]::NewGuid().ToString("N")
docker run --detach --rm `
    --name auction-stage2-postgres `
    --publish 127.0.0.1:55433:5432 `
    --env POSTGRES_USER=auction_test `
    --env "POSTGRES_PASSWORD=$env:AUCTION_DB_TEST_PASSWORD" `
    --env POSTGRES_DB=auction_stage2_test `
    postgres:17.12-bookworm

$env:ConnectionStrings__AuctionDb = "Host=127.0.0.1;Port=55433;Database=auction_stage2_test;Username=auction_test;Password=$env:AUCTION_DB_TEST_PASSWORD"
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:ASPNETCORE_URLS = "http://127.0.0.1:5098"
dotnet run --project src\Auction.Api --no-launch-profile
```

Sau khi dừng API, xóa container kiểm thử bằng:

```powershell
docker stop auction-stage2-postgres
Remove-Item Env:AUCTION_DB_TEST_PASSWORD, Env:ConnectionStrings__AuctionDb
```
