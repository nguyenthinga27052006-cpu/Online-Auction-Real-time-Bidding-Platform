# Hệ thống đấu giá trực tuyến

## Giai đoạn 5 — Auction Hub realtime

Solution hiện có Auction.Api, PostgreSQL, dịch vụ gRPC Bid Validation, RabbitMQ Outbox Publisher, Audit Worker và Auction Hub dùng SignalR. Bid được chấp nhận và sự kiện `BidAccepted` được ghi trong cùng transaction PostgreSQL; Publisher gửi sự kiện bền vững tới hai queue sau khi broker xác nhận. Audit Worker ghi nhận sự kiện theo `EventId` duy nhất rồi mới ACK. Realtime consumer chuyển `BidAccepted` từ queue tới các kết nối đang theo dõi đúng phiên đấu giá.

## Yêu cầu

- .NET SDK 10.0.404 trở lên trong nhánh .NET 10.
- PostgreSQL đang chạy và một database đã được tạo, ví dụ `online_auction`.
- RabbitMQ đang chạy tại `localhost:5672` (mặc định local `guest/guest`) hoặc cung cấp cấu hình kết nối qua environment.

Các service dùng chung project `Auction.Contracts`. Build và kiểm tra solution:

```powershell
dotnet build OnlineAuctionSystem.sln --configuration Release
```

Từ PowerShell, đặt connection string rồi chạy API:

```powershell
$env:ConnectionStrings__AuctionDb = "Host=localhost;Port=5432;Database=online_auction;Username=<your-user>;Password=<your-password>"
$env:Grpc__BidValidationUrl = "http://127.0.0.1:5080"
$env:RabbitMq__HostName = "localhost"
$env:RabbitMq__Port = "5672"
$env:RabbitMq__UserName = "guest"
$env:RabbitMq__Password = "guest"
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --no-build --configuration Release --project src\Auction.Api
```

Trước đó, chạy validator trong một PowerShell riêng:

```powershell
$env:ASPNETCORE_URLS = "http://127.0.0.1:5080"
dotnet run --no-build --configuration Release --project src\BidValidation.GrpcService --no-launch-profile
```

Chạy Audit Worker trong PowerShell thứ ba, dùng cùng database và cấu hình RabbitMQ:

```powershell
$env:ConnectionStrings__AuctionDb = "Host=localhost;Port=5432;Database=online_auction;Username=<your-user>;Password=<your-password>"
$env:RabbitMq__HostName = "localhost"
$env:RabbitMq__Port = "5672"
$env:RabbitMq__UserName = "guest"
$env:RabbitMq__Password = "guest"
dotnet run --no-build --configuration Release --project src\Audit.Worker
```

Khi khởi động, API áp dụng migration cho auctions, bids, bid requests và outbox; Audit Worker áp dụng migration audit riêng với bảng lịch sử migration riêng. Database PostgreSQL phải tồn tại và truy cập được. API yêu cầu URL HTTP/HTTPS hợp lệ cho `Grpc:BidValidationUrl`. Nếu validator không truy cập được, bid mới trả lỗi 503/504. Nếu RabbitMQ tạm thời không truy cập được, API vẫn nhận bid hợp lệ và Publisher thử gửi lại Outbox sau; cấu hình thật nên dùng environment/user secrets thay vì ghi thông tin xác thực vào source.

Publisher khai báo durable topic exchange `auction.events`, durable queue `auction.realtime.q` và `auction.audit.q`, cùng binding `auction.bid.accepted`. Message persistent có `MessageId` ổn định theo EventId; Outbox chỉ đánh dấu đã gửi sau publisher confirm. Có thể phát lại message, nên Audit Worker khử trùng lặp theo EventId, ghi audit trong transaction PostgreSQL rồi ACK. Realtime consumer đọc `auction.realtime.q`, kiểm tra contract của sự kiện, gửi sự kiện tới group SignalR tương ứng rồi ACK; message sai định dạng bị reject, lỗi chuyển tiếp được requeue. Vì sự kiện realtime có thể được gửi lại, client nên xử lý lặp theo `EventId` hoặc `BidSequence`.

Contract protobuf dùng chung nằm tại `src\Auction.Contracts\Protos\bid_validation.proto`. Validator lắng nghe HTTP/2; không bật HTTP/1 trên endpoint gRPC.

Để xem các migration bằng local EF Core tool:

```powershell
dotnet tool restore
dotnet tool run dotnet-ef migrations list `
    --project src\Auction.Api `
    --startup-project src\Auction.Api
dotnet tool run dotnet-ef migrations list `
    --project src\Audit.Worker `
    --startup-project src\Audit.Worker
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

## Auction Hub realtime

Hub được ánh xạ tại `/hubs/auction`. Client kết nối bằng danh tính `X-Demo-User` trong môi trường Development; chỉ persona `bidder` được theo dõi phiên:

- `WatchAuction(auctionId)` kiểm tra ID và phiên tồn tại trước khi thêm kết nối vào group do server tạo `auction:{auctionId}`.
- `StopWatchingAuction(auctionId)` gỡ kết nối hiện tại khỏi group đó.
- Sự kiện server gửi tới client là `BidAccepted`, với payload theo `BidAcceptedEvent` gồm `EventId`, `AuctionId`, `BidId`, `BidderId`, `CurrentPriceVnd` và `BidSequence` cùng metadata của contract.

Mỗi group chỉ nhận sự kiện của phiên có cùng `AuctionId`. SignalR không phải lịch sử chuẩn và không phát lại những sự kiện đã lỡ trong lúc mất kết nối. Sau khi kết nối lại, client cần gọi lại `WatchAuction(auctionId)` để vào group, tải lại snapshot qua `GET /auctions/{id}` và lịch sử qua `GET /auctions/{id}/bids`; client có thể dùng `EventId` hoặc `BidSequence` để nhận biết sự kiện lặp.

## Kiểm tra

```powershell
dotnet test OnlineAuctionSystem.sln --configuration Release
```

Các kiểm thử tự động bao phủ quy tắc giá, ánh xạ các mô hình EF Core và gọi validator qua gRPC thực trên HTTP/2 loopback. Bốn integration test dùng PostgreSQL/RabbitMQ riêng kiểm tra Outbox Publisher, Audit Worker, phân phối realtime theo group và toàn luồng bid HTTP tới SignalR.

Integration test cần PostgreSQL và RabbitMQ dành riêng cho kiểm thử. Chúng chỉ chạy khi có `AUCTION_TEST_AUCTIONDB` và `AUCTION_TEST_RABBITMQ_HOST`; nếu thiếu, bốn test sẽ được đánh dấu skipped. Không trỏ các biến này tới database hoặc broker đang dùng thật vì test tự áp dụng migration và tạo message.

Ví dụ khởi chạy dịch vụ tạm trên loopback bằng PowerShell:

```powershell
$env:AUCTION_TEST_PASSWORD = [guid]::NewGuid().ToString("N")
docker run --detach --rm `
    --name auction-stage4-it-postgres `
    --publish 127.0.0.1:55436:5432 `
    --env POSTGRES_USER=auction_test `
    --env "POSTGRES_PASSWORD=$env:AUCTION_TEST_PASSWORD" `
    --env POSTGRES_DB=auction_stage4_test `
    postgres:17.12-bookworm

docker run --detach --rm `
    --name auction-stage4-it-rabbitmq `
    --publish 127.0.0.1:5674:5672 `
    --env RABBITMQ_DEFAULT_USER=auction_test `
    --env "RABBITMQ_DEFAULT_PASS=$env:AUCTION_TEST_PASSWORD" `
    rabbitmq:4-management

for ($attempt = 0; $attempt -lt 60; $attempt++) {
    docker exec auction-stage4-it-postgres pg_isready -U auction_test -d auction_stage4_test *> $null
    if ($LASTEXITCODE -eq 0) { break }
    Start-Sleep -Seconds 1
}
if ($LASTEXITCODE -ne 0) { throw "PostgreSQL test container did not become ready." }

for ($attempt = 0; $attempt -lt 90; $attempt++) {
    docker exec auction-stage4-it-rabbitmq rabbitmq-diagnostics -q ping *> $null
    if ($LASTEXITCODE -eq 0) { break }
    Start-Sleep -Seconds 1
}
if ($LASTEXITCODE -ne 0) { throw "RabbitMQ test container did not become ready." }

$env:AUCTION_TEST_AUCTIONDB = "Host=127.0.0.1;Port=55436;Database=auction_stage4_test;Username=auction_test;Password=$env:AUCTION_TEST_PASSWORD"
$env:AUCTION_TEST_RABBITMQ_HOST = "127.0.0.1"
$env:AUCTION_TEST_RABBITMQ_PORT = "5674"
$env:AUCTION_TEST_RABBITMQ_USERNAME = "auction_test"
$env:AUCTION_TEST_RABBITMQ_PASSWORD = $env:AUCTION_TEST_PASSWORD

# Chạy riêng bốn integration tests có RabbitMQ: Publisher, Audit Worker và SignalR
dotnet test tests\Auction.Api.Tests\Auction.Api.Tests.csproj `
    --configuration Release --filter "FullyQualifiedName~RabbitMq"

# Chạy toàn bộ suite; cả bốn integration test đều được thực thi
dotnet test OnlineAuctionSystem.sln --configuration Release

docker stop auction-stage4-it-rabbitmq
docker stop auction-stage4-it-postgres
Remove-Item Env:AUCTION_TEST_AUCTIONDB, Env:AUCTION_TEST_RABBITMQ_HOST, Env:AUCTION_TEST_RABBITMQ_PORT, Env:AUCTION_TEST_RABBITMQ_USERNAME, Env:AUCTION_TEST_RABBITMQ_PASSWORD, Env:AUCTION_TEST_PASSWORD
```

Sau khi dừng, các container `--rm` sẽ bị gỡ bỏ. Integration test `AcceptsHttpBidAndStreamsItThroughOutboxToWatchingClient` khởi chạy validator gRPC, Auction API, Outbox Publisher, realtime consumer và client SignalR thật. Test tạo phiên qua REST, theo dõi phiên qua Hub, gửi bid hợp lệ qua REST, xác minh bid/event và trạng thái Outbox đã publish, rồi xác nhận bid bị từ chối không tạo sự kiện realtime. Audit Worker tiếp tục được kiểm tra riêng bởi integration test của nó.

Có thể chạy PostgreSQL tạm bằng Docker để kiểm thử API. Container chỉ công bố cổng trên loopback và tự xóa khi dừng:

```powershell
$env:AUCTION_DB_TEST_PASSWORD = [guid]::NewGuid().ToString("N")
docker run --detach --rm `
    --name auction-stage4-postgres `
    --publish 127.0.0.1:55434:5432 `
    --env POSTGRES_USER=auction_test `
    --env "POSTGRES_PASSWORD=$env:AUCTION_DB_TEST_PASSWORD" `
    --env POSTGRES_DB=auction_stage4_test `
    postgres:17.12-bookworm

dotnet build OnlineAuctionSystem.sln --configuration Release

$env:ConnectionStrings__AuctionDb = "Host=127.0.0.1;Port=55434;Database=auction_stage4_test;Username=auction_test;Password=$env:AUCTION_DB_TEST_PASSWORD"
$env:Grpc__BidValidationUrl = "http://127.0.0.1:5080"
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:ASPNETCORE_URLS = "http://127.0.0.1:5098"
dotnet run --no-build --configuration Release --project src\Auction.Api --no-launch-profile
```

Chạy validator và Audit Worker trong hai PowerShell khác bằng các lệnh ở trên. RabbitMQ phải được khởi chạy riêng. Sau khi dừng tiến trình kiểm thử, xóa container PostgreSQL bằng:

```powershell
docker stop auction-stage4-postgres
Remove-Item Env:AUCTION_DB_TEST_PASSWORD, Env:ConnectionStrings__AuctionDb
```
