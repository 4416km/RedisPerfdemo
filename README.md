# RedisPerfdemo

Windows Azure App Service で動作する ASP.NET (.NET Framework 4.8) の Redis アクセスサンプルです。接続には StackExchange.Redis を使い、文字列と Hash の基本操作、接続確認を実行できます。アクセスパターンは独立したクラスに分けてあり、追加のパターンを実装しやすい構成です。

## 機能

- Redis 接続確認 (PING と応答時間)
- String: 値の書き込み (任意の有効期限付き) と読み取り
- Hash: フィールドの書き込みと読み取り
- Redis 接続はアプリケーション内で共有し、要求ごとに接続を作り直しません

## ローカルでの実行

1. Visual Studio 2022、.NET Framework 4.8 Developer Pack、IIS Express を用意します。
2. Redis を起動します。初期設定は `localhost:6379` です。
3. PowerShell でリポジトリのルートから発行し、IIS Express で起動します。

```powershell
dotnet restore
dotnet publish .\RedisPerfdemo.csproj -c Debug -o .\publish
& "$env:ProgramFiles\IIS Express\iisexpress.exe" /path:"$PWD\publish" /port:8080
```

ブラウザーで `http://localhost:8080` を開きます。

すべての Redis 接続先で StackExchange.Redis 標準形式の `RedisConnectionString` を使います。環境変数 `RedisConnectionString` が `Web.config` の `appSettings` より優先されます。リポジトリの `Web.config` にはローカル開発用の `localhost:6379,abortConnect=false` が設定されています。ローカル Redis に認証が不要なら環境変数を設定せず実行できます。例:

```powershell
$env:RedisConnectionString = "localhost:6379,password=<your-secret>,abortConnect=false"
```

環境変数と `appSettings` のどちらも空または未設定の場合は設定エラーとなり、暗黙に localhost へ接続するフォールバックはありません（ローカル開発の `Web.config` には明示的な初期値があります）。

## Azure Cache for Redis への TLS 接続

Azure Cache for Redis も同じ標準形式を使います。TLS ポート **6380** と TLS を接続文字列で明示します。

Windows App Service の **設定 > 環境変数 > アプリ設定** に、キー `RedisConnectionString` と次の形式の値を登録し、保存後にアプリを再起動します。

```text
<cache-name>.redis.cache.windows.net:6380,password=<your-access-key>,ssl=True,abortConnect=False,connectRetry=3
```

アクセスキーはソースコードや `Web.config` に書かず、App Service のシークレット管理で設定してください。必要なら Key Vault 参照を利用できます。TLS は接続文字列の `ssl=True` で有効化され、StackExchange.Redis/.NET の既定の証明書検証を使用します。アプリは証明書検証を無効にせず、TLS 接続に失敗した際に平文へフォールバックしません。Redis 接続失敗のログも例外型のみを記録し、例外メッセージや接続文字列は出しません。

**設定移行:** 以前のバージョンで `RedisConnectionMode=AzureCache`、`RedisHost`、`RedisPassword` のみを設定していた App Service は、上記の接続文字列を `RedisConnectionString` として追加してください。これらの Azure 専用設定は今後読み取られません。環境変数 `RedisConnectionString` が `Web.config` の値より優先されます。既存の `RedisConnectionString` でローカル接続している構成はそのまま利用できます。値を設定しない場合は fail-closed です。

**Azure 側の前提条件:** キャッシュのパブリックネットワークアクセスを有効にし、キャッシュのファイアウォールで App Service の **すべての outbound IP addresses / possible outbound IP addresses** から TCP 6380 への接続を許可します。スケール、デプロイ スロット、プラン変更で送信 IP が変わる場合があります。固定の送信元 IP 制限が必要なら、Azure 側で NAT Gateway などの固定エグレス構成を別途設計してください。App Service からキャッシュの DNS 名を解決でき、インターネット経由の TCP 6380 が許可されていることも確認します。Redis のファイアウォール機能やパブリックアクセス制御は SKU/構成に依存します。必要なアクセス制御が利用できないキャッシュではインターネット公開を避けてください。TLS は通信を暗号化しますが、Redis キーのアクセス制御の代わりにはなりません。
接続文字列が自動的に接続先を切り替えることはありません。Azure Cache 用 App Service には Azure Cache の値を明示し、ローカル開発用の `Web.config` 値を本番接続先として使わないでください。

## Windows App Service へのデプロイ

1. App Service の OS を **Windows**、スタックを **.NET**、.NET Framework バージョンを **v4.8** にします。
2. 発行ファイルを作成し、ZIP デプロイします。

```powershell
dotnet publish .\RedisPerfdemo.csproj -c Release -o .\publish
Compress-Archive -Path .\publish\* -DestinationPath .\site.zip -Force
az webapp deploy --resource-group <resource-group> --name <app-name> --src-path .\site.zip --type zip
```

3. App Service の **設定 > 環境変数 > アプリ設定** に Azure Cache 用の `RedisConnectionString` を設定します。秘密情報をソース、`Web.config`、発行プロファイル、コミット対象ファイルに記載しないでください。
4. キャッシュ側の公開アクセス、ファイアウォール、ポート許可を確認し、アプリ設定を保存して再起動します。発行先のホームページから **PING**、String、Hash を確認します。

Redis サーバー側でも App Service からのネットワーク接続を許可してください。接続エラーは画面に一般的な概要が表示され、ASP.NET の Trace には接続先や認証情報を含まない例外型だけが記録されます。

## Redis Web API

ASP.NET Web API 2 (`/api/redis`) は JSON を受け取り、`Accept: application/json` で JSON を返します。キーやフィールド、メンバーをクエリ文字列に指定するときは URL エンコードしてください。空文字の値・メンバーは使用できます。既存のキーを異なるデータ型として扱うと Redis エラーになります。

**セキュリティ:** このデモには認証・認可がなく、Web ページと API の利用者は指定した Redis キーを読み書き・削除できます。インターネットに公開する前に App Service Authentication 等によるアクセス制御とネットワーク制限を必ず構成し、HTTPS のみを有効にしてください。共有 Redis や実データでの利用は避け、専用の権限とデータ領域を使用してください。接続情報は API に渡さず、環境変数で設定します。

| メソッド | パス (`/api/redis` 以下) | 入力 / 成功時の結果 |
| --- | --- | --- |
| GET | `/ping` | `{ "milliseconds": 1.2 }` |
| GET | `/keys/exists?key=...` | `{ "exists": true }` |
| DELETE | `/keys?key=...` | `{ "deleted": true }` |
| PUT | `/keys/expiry` | `{ "key": "k", "seconds": 60 }` → `{ "updated": true }` |
| GET | `/keys/ttl?key=...` | `{ "milliseconds": 60000 }` (`-1`: 期限なし、`-2`: キーなし) |
| GET | `/strings?key=...` | `{ "value": "..." }` |
| PUT | `/strings` | `{ "key": "k", "value": "v", "expirySeconds": 60 }` → `{ "stored": true }` |
| POST | `/strings/increment` | `{ "key": "k", "amount": 1 }` → `{ "value": 1 }` (64-bit 整数の原子的な加算) |
| GET | `/hashes?key=...&field=...` | `{ "value": "..." }` |
| PUT | `/hashes` | `{ "key": "k", "field": "f", "value": "v" }` → `{ "added": true }` |
| DELETE | `/hashes?key=...&field=...` | `{ "deleted": true }` |
| POST | `/lists/push` | `{ "key": "k", "value": "v", "side": "left" }` → `{ "length": 1 }` |
| POST | `/lists/pop` | `{ "key": "k", "side": "right" }` → `{ "value": "v" }` |
| GET | `/lists?key=...&start=0&stop=99` | `{ "values": ["..."] }` |
| PUT | `/sets` | `{ "key": "k", "member": "m" }` → `{ "added": true }` |
| DELETE | `/sets?key=...&member=...` | `{ "removed": true }` |
| GET | `/sets/contains?key=...&member=...` | `{ "contains": true }` |
| GET | `/sets/sample?key=...&count=10` | `{ "members": ["..."] }` (重複なしのランダム抽出、最大 1,000 件) |
| PUT | `/sorted-sets` | `{ "key": "k", "member": "m", "score": 1.5 }` → `{ "added": true }` |
| DELETE | `/sorted-sets?key=...&member=...` | `{ "removed": true }` |
| GET | `/sorted-sets/score?key=...&member=...` | `{ "score": 1.5 }` |
| GET | `/sorted-sets?key=...&start=0&stop=99` | `{ "entries": [{ "member": "m", "score": 1.5 }] }` (昇順) |

`expirySeconds` は省略可能です。指定する場合とキーの期限更新は 1～31,536,000 秒です。String の再書き込み時に省略すると既存の有効期限は消えます。リストの side は `left` または `right`、範囲の start と stop は 0 以上の包含インデックスで、最大 1,000 件です。キーとフィールドは 1～1,024 文字、値とメンバーは最大 65,536 文字です。Redis のテキスト値向け API であり、バイナリ値の往復は対象外です。`added` は新規追加かどうかを表し、既存 Hash フィールドや Sorted Set メンバーの更新では `false` でも書き込みは成功しています。

無効な入力は 400、存在しない String・Hash フィールド・Sorted Set スコアや空リストの pop は 404、Redis が操作を拒否した場合は 409、接続などの失敗は 503 を返します。欠損リスト・Sorted Set の範囲取得は空配列です。削除、存在確認、期限更新では対象がなければ `false` です。複数キー操作、SCAN、Pub/Sub、トランザクション、Lua などはこの初期 API の対象外です。

例:

```powershell
$base = 'http://localhost:8080/api/redis'
Invoke-RestMethod -Method Put -Uri "$base/strings" -ContentType 'application/json' -Body '{"key":"demo:key","value":"hello","expirySeconds":60}'
Invoke-RestMethod -Method Get -Uri "$base/strings?key=demo%3Akey"
Invoke-RestMethod -Method Put -Uri "$base/hashes" -ContentType 'application/json' -Body '{"key":"demo:hash","field":"name","value":"Redis"}'
```

ローカルでアプリと Redis を起動した状態で `.\tests\api-smoke.ps1` を実行すると、ランダムな専用キーを使い主要操作を検証し、作成したキーを削除します。

## 接続中 Redis サーバーの情報

ホーム画面の **Connected Redis server** で **Refresh server information** を押すと、`GET /api/redis/server-info` から現在の接続状態、TLS有効/無効、接続先ホスト/ポートを確認できます。RedisがINFOを許可している場合は、サーバーバージョン、モード、役割、稼働秒数、接続クライアント数も表示します。INFOの応答全体は返さず、これらの固定フィールドのみを抽出し、バージョン・列挙値・数値を検証します。

パスワード、ユーザー名、接続文字列、ConfigurationOptions、INFO応答全体、例外内容は画面/API応答/ログ/テレメトリに出しません。画面は値をHTMLとして解釈せずテキスト表示します。接続できない場合はHTTP 503と固定のエラー表示、接続後にINFOだけ取得できない場合は接続状態を維持したままサーバー詳細を「unavailable」と表示します。StackExchange.Redis は標準設定でINFOを管理コマンドとして扱うため、詳細表示には接続文字列の `allowAdmin=True` と、Redis ACL/サービス側のINFO許可が必要です。このアプリは管理コマンド許可を自動で有効化しません。`allowAdmin=True` はクライアント側の管理コマンド制限を緩めるため、本番接続へ安易に追加せず、必要性とRedis権限を確認してください。許可されていない場合でも接続状態・TLS・ホスト/ポートは確認できますが、サーバー詳細は表示されません。

## Redis アクセスシミュレーター

ホーム画面の **Redis access simulation** から、`string-read-write` または `hash-read-write` を5秒から60分まで選択して開始・停止できます（5秒、10秒、30秒、1分、2分、5分、10分、30分、60分）。String は専用のランダムキーに `SET` / `GET`、Hash は専用キーとランダム field に `HSET` / `HGET` を行い、約1秒待って繰り返します。Hash では最初の `HSET` 後に `EXPIRE` を一度実行します。画面は1秒ごとに状態と各操作の成功/失敗、応答時間、固定エラー分類を更新します。操作履歴は直近128件に制限し、1実行あたりのサイクル数も最大3,600回です。キー、field、値は表示・API応答・アプリのテレメトリに含まれません。Redis が利用できない場合も失敗状態が表示されます。

| メソッド | パス | 用途 |
| --- | --- | --- |
| POST | `/api/redis/simulation/start` | `{ "pattern": "hash-read-write", "durationSeconds": 600 }` または `string-read-write` で開始 (`durationSeconds`: 5～3,600) |
| GET | `/api/redis/simulation/runs/{id}` | 実行状態と直近の最大128操作を取得 |
| POST | `/api/redis/simulation/runs/{id}/stop` | 実行中のシミュレーションを停止 |

開始はプロセスごとに同時1件、開始間隔5秒、実行時間最大3,600秒に制限されます。Redis キーは `redisperfdemo:simulation:<random-id>` 名前空間に生成され、選択時間に5分を加えたTTLを設定します（最大65分）。正常終了・停止時は削除の前にTTLを5分へ短縮し、`DEL` を試みます。cleanup が失敗した場合でもキーは有限時間で期限切れになりますが、停止直後やアプリ recycle 時には最大で選択時間＋5分程度残る可能性があります。ブラウザーを閉じても、明示的に停止するか指定時間が終わるまでサーバー側のシミュレーションは継続します。1秒待機と3,600サイクル上限により、シミュレーション操作 telemetry は1実行あたり最大約7,203件（Hashの場合）です。Redis の操作履歴は128件に制限され、状態APIは直近分だけを返します。既存の Web API や Web Forms の任意キー操作とは異なるキーですが、共有または本番データベースではなく専用のテスト用 Redis を使ってください。

このデモの API は認証なしです。開始間隔と同時実行の制限はアプリプロセスごとの簡易ガードにすぎず、認可や強固なレート制限ではありません。公開前に App Service Authentication 等でアクセスを保護し、ネットワーク制限も構成してください。指定時間は上限であり、完走を保証しません。App Service の再起動・リサイクル・デプロイ、プロセス障害、長時間のRedis応答などで実行が中断または遅延し得ます。複数インスタンスでは実行状態と制限が各インスタンスで独立し、後続の状態確認・停止要求が別インスタンスへ届くと404になることがあります。再起動・リサイクル時は実行状態を失い、バックグラウンド処理はキャンセルされます。実行状態を複数インスタンス間で共有する機能はありません。

## Application Insights (任意)

既存の Application Insights リソースの接続文字列を、Windows App Service の **設定 > 環境変数 > アプリ設定** で `APPLICATIONINSIGHTS_CONNECTION_STRING` に設定し、アプリを再起動します。ローカルでは IIS Express の起動前に同名の環境変数を設定します。接続文字列をリポジトリやログへ記載しないでください。未設定または空の場合、アプリの Application Insights SDK はテレメトリを送信しません。初期化に失敗した場合はエラーがアプリケーションの Trace に記録されます。計測データの取り込み・保持には Azure 側の料金が発生する場合があります。

Web API の処理が完了するとカスタムイベント `RedisApiExecution` を送信します。許可リストにある固定の API 操作名 (`operation`)、HTTP メソッド (`method`)、結果分類 (`result`: `success`、`invalid_request`、`not_found`、`redis_rejected`、`unavailable`、`server_error`、`client_error`)、HTTP ステータス (`statusCode`)、所要時間ミリ秒 (`durationMs`) を記録します。未登録の API パスは `unmatched`、未対応メソッドは `OTHER` として扱います。成功・失敗は HTTP ステータスの分類であり、たとえば `added: false` という正常応答の内容までは記録しません。計測は Web API パイプラインを通過したリクエストが対象で、IIS や認証機構によってそれ以前に拒否されたリクエストは対象外です。SDK のバッファリングやアプリ停止によりイベントが失われる場合があります。

シミュレーションの各 Redis 操作では、`RedisSimulationOperation` カスタムイベントに固定パターン名、`SET`/`GET`/`HSET`/`HGET`/`EXPIRE`/`DEL` 操作名、結果、所要時間、および許可リスト形式のエラー分類を記録します。開始要求の request telemetry に明示的に相関します。シミュレーターは HTTP request の profiler セッション外で動作するため、Redis dependency telemetry ではなくこのカスタムイベントを使用します。テレメトリには Redis キー、field、値、接続先、接続文字列、例外内容を記録しません。

```kusto
customEvents
| where name == "RedisSimulationOperation"
| project timestamp, operation_Id, operation_ParentId,
    pattern = tostring(customDimensions.pattern),
    command = tostring(customDimensions.operation),
    result = tostring(customDimensions.result),
    errorCategory = tostring(customDimensions.errorCategory),
    durationMs = todouble(customMeasurements.durationMs)
| order by timestamp desc
```

Application Insights が有効な Redis API 要求では、StackExchange.Redis profiler が完了した Redis command ごとに `Redis` dependency telemetry も送信します。`Name` は `DEL`、`EXISTS`、`EXPIRE`、`GET`、`HDEL`、`HGET`、`HSET`、`INCRBY`、`LPOP`、`LPUSH`、`LRANGE`、`PING`、`PTTL`、`RPOP`、`RPUSH`、`SADD`、`SET`、`SISMEMBER`、`SRANDMEMBER`、`SREM`、`ZADD`、`ZRANGE`、`ZREM`、`ZSCORE` のいずれかで、未知の command は `OTHER`、`Target` は固定値 `redis` です。所要時間に加えて queue、send、response、completion の区間をミリ秒で記録します。要求ごとの上限は64 commandです。要求終了時に profiler 結果を SDK に渡し、要求ごとのネットワーク `Flush()` は行いません。要求外の非 HTTP 操作、未設定時、対象外ルート、要求終了後に遅れて完了した操作は計測しません。profiler は command 成功・失敗を保証しないため、その状態は記録しません。

この dependency telemetry は command 名と時間だけを含み、Redis endpoint、DB 番号、flags、statement/data、キー、値、引数、接続文字列、例外内容は含みません。既存の App Service 自動計測等が別経路で追加収集する場合は別途確認が必要です。Logs では次のクエリで確認できます。

```kusto
dependencies
| where type == "Redis"
| project timestamp, command = name, duration, target, operation_Id, operation_ParentId,
    queueMs = todouble(customMeasurements.creationToEnqueuedMs),
    sendQueueMs = todouble(customMeasurements.enqueuedToSendingMs),
    responseMs = todouble(customMeasurements.sentToResponseMs),
    completionMs = todouble(customMeasurements.responseToCompletionMs)
| order by timestamp desc
```

Application Insights の Logs で、たとえば次のように確認できます。

```kusto
customEvents
| where name == "RedisApiExecution"
| project timestamp, operation_Id, operation_ParentId,
    operation = tostring(customDimensions.operation),
    method = tostring(customDimensions.method), result = tostring(customDimensions.result),
    statusCode = todouble(customMeasurements.statusCode),
    durationMs = todouble(customMeasurements.durationMs)
| order by timestamp desc
```

要求 telemetry の確認:

```kusto
requests
| where name contains "Redis API "
| project timestamp, name, id, operation_Id, resultCode, success, duration
| order by timestamp desc
```

認識済みの Redis API HTTP 要求ごとに、正規化済み HTTP メソッドと固定ルート名を使った request name、応答コード、所要時間だけを持つ `RequestTelemetry` を作成し、URL は設定しません。custom event と Redis dependency は同じ要求の `operation_Id` を持ち、`operation_ParentId` はその request telemetry の `Id` を指します。要求コンテキストは要求ごとに生成し、共有 `TelemetryClient.Context` を変更しないため、同時要求間で相関 ID が混線しません。

このアプリの計測はリクエスト URL、クエリ文字列、本文、ヘッダー、Redis のキー・値・フィールド・メンバー、接続文字列、例外内容を送信しません。アプリ側では自動リクエスト・依存関係・例外収集に頼らず、許可した情報だけを明示的に記録します。ただし App Service や他のエージェントの自動計測・ログ転送が別途有効な場合、この制限は適用されません。公開前にそれらの設定を確認し、機密情報が収集されないよう無効化または適切に制限してください。

テレメトリの送信内容は外部サービスへ送らないメモリ内チャネルを使い、`dotnet run --project .\tests\TelemetryTests\TelemetryTests.csproj -c Release` で検証できます。Redis profiler の command timing、要求分離、件数上限、機密情報非出力もこのテストで確認します。

## アクセスパターンの追加

`RedisAccessPatterns` の各クラスは `IDatabase` を受け取り、1 つの Redis データ型の操作を担当します。新しいデータ型や操作を追加するときは同じ形のクラスを作り、ページのイベントハンドラーから呼び出してください。接続の生成とライフサイクル管理は `RedisConnectionProvider` に集約しています。

## 検証

Visual Studio 2022 / .NET Framework 4.8 Developer Pack がある環境では、NuGet パッケージを復元して `RedisPerfdemo.csproj` をビルドできます。Redis サーバーが起動していない場合、PING やデータ操作は接続エラーになります。
