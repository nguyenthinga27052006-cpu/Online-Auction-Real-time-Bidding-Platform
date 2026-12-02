# Hệ thống đấu giá trực tuyến

## Giai đoạn 3 — gRPC Bid Validation

Solution hiện có Auction.Api, PostgreSQL và dịch vụ gRPC độc lập để kiểm tra sơ bộ bid. RabbitMQ, SignalR, Scheduler, Dockerfile/Docker Compose và kết quả đấu giá thuộc các giai đoạn sau.

## Yêu cầu

- .NET SDK 10.0.404 trở lên trong nhánh .NET 10.
- PostgreSQL đang chạy và một database rỗng đã được tạo, ví dụ `online_auction`.

Hai service cùng tham chiếu project `Auction.Contracts`. Trước khi chạy chúng lần đầu, hãy build solution một lần; sau đó khởi chạy từng service bằng `--no-build` để tránh hai tiến trình cùng ghi các tệp build dùng chung:

```powershell
dotnet build OnlineAuctionSystem.sln --configuration Debug
```

Từ PowerShell, đặt connection string rồi chạy API:

```powershell
$env:ConnectionStrings__AuctionDb = "Host=localhost;Port=5432;Database=online_auction;Username=<your-user>;Password=<your-password>"
$env:Grpc__BidValidationUrl = "http://127.0.0.1:5080"
dotnet run --no-build --configuration Debug --project src\Auction.Api
```

Trước đó, chạy validator trong một PowerShell riêng:

```powershell
$env:ASPNETCORE_URLS = "http://127.0.0.1:5080"
dotnet run --no-build --configuration Debug --project src\BidValidation.GrpcService --no-launch-profile
```

Khi khởi động, API áp dụng các EF Core migration đang chờ bằng `MigrateAsync`; database PostgreSQL phải tồn tại và truy cập được. API yêu cầu một URL HTTP/HTTPS hợp lệ cho `Grpc:BidValidationUrl`. Nếu validator không truy cập được, bid mới trả lỗi 503/504 và không lưu kết quả idempotency; có thể retry cùng key. Cấu hình thật nên được cung cấp qua environment/user secrets, không ghi vào source.

Contract protobuf dùng chung nằm tại `src\Auction.Contracts\Protos\bid_validation.proto`. Validator lắng nghe HTTP/2; không bật HTTP/1 trên endpoint gRPC.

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

Các kiểm thử tự động bao phủ quy tắc giá, ánh xạ mô hình EF Core và gọi validator qua gRPC thực trên HTTP/2 loopback. Kiểm thử toàn luồng API cần PostgreSQL đang chạy; cấu hình connection string, khởi chạy validator và API trong hai PowerShell, rồi gọi các endpoint ở trên.

Có thể chạy PostgreSQL tạm bằng Docker để kiểm thử API. Container chỉ công bố cổng trên loopback và tự xóa khi dừng:

```powershell
$env:AUCTION_DB_TEST_PASSWORD = [guid]::NewGuid().ToString("N")
docker run --detach --rm `
    --name auction-stage3-postgres `
    --publish 127.0.0.1:55434:5432 `
    --env POSTGRES_USER=auction_test `
    --env "POSTGRES_PASSWORD=$env:AUCTION_DB_TEST_PASSWORD" `
    --env POSTGRES_DB=auction_stage3_test `
    postgres:17.12-bookworm

dotnet build OnlineAuctionSystem.sln --configuration Debug

$env:ConnectionStrings__AuctionDb = "Host=127.0.0.1;Port=55434;Database=auction_stage3_test;Username=auction_test;Password=$env:AUCTION_DB_TEST_PASSWORD"
$env:Grpc__BidValidationUrl = "http://127.0.0.1:5080"
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:ASPNETCORE_URLS = "http://127.0.0.1:5098"
dotnet run --no-build --configuration Debug --project src\Auction.Api --no-launch-profile
```

Chạy validator trong một PowerShell khác bằng `ASPNETCORE_URLS=http://127.0.0.1:5080` và `dotnet run --no-build --configuration Debug --project src\BidValidation.GrpcService --no-launch-profile`. Sau khi dừng cả hai tiến trình, xóa container kiểm thử bằng:

```powershell
docker stop auction-stage3-postgres
Remove-Item Env:AUCTION_DB_TEST_PASSWORD, Env:ConnectionStrings__AuctionDb
```
