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

接続文字列をソース管理対象外の環境変数 `RedisConnectionString` に設定すると、`Web.config` の初期値より優先されます。例:

```powershell
$env:RedisConnectionString = "localhost:6379,password=<your-secret>,abortConnect=false"
```

ローカル Redis に認証が不要なら環境変数を設定せず、そのまま実行できます。ローカル用 `RedisConnectionString` は互換性のためそのまま利用されます。

## Azure Cache for Redis への TLS 接続

`RedisConnectionMode` を `AzureCache` にすると、アプリは `RedisHost` と `RedisPassword` を使い、Azure Cache for Redis の TLS ポート **6380** に接続します。このモードでは TLS を常に有効にし、証明書検証用ホスト名を `RedisHost` と一致させます。証明書の検証を無効にするコールバックは設定せず、TLS エラー時に平文へフォールバックもしません。`RedisHost` には Azure Portal に表示される DNS ホスト名だけを設定し、`https://` やポート番号は付けません。`RedisPassword` にはキャッシュのアクセスキーを設定します。

Windows App Service の **設定 > 環境変数 > アプリ設定** に次を登録し、保存後にアプリを再起動します。

| 名前 | 値 |
| --- | --- |
| `RedisConnectionMode` | `AzureCache` |
| `RedisHost` | `<cache-name>.redis.cache.windows.net` |
| `RedisPassword` | Azure Cache for Redis のアクセスキー |

`RedisPassword` はソースコードや `Web.config` に書かず、App Service のシークレット管理で設定してください。必要なら Key Vault 参照を利用できます。アプリは `RedisHost` と `RedisPassword` をログ、画面、Application Insights のイベントに出力しません。Redis 接続失敗のログも例外型のみを記録し、例外メッセージや接続文字列は出しません。認証は Azure Cache for Redis のアクセスキー方式です。Microsoft Entra 認証を使う場合はキャッシュ側の認証設定、アプリのマネージド ID とデータアクセス許可、トークン更新に対応する Redis クライアント統合が別途必要であり、このサンプルの `AzureCache` モードには含めていません。

**Azure 側の前提条件:** キャッシュのパブリックネットワークアクセスを有効にし、キャッシュのファイアウォールで App Service の **すべての outbound IP addresses / possible outbound IP addresses** から TCP 6380 への接続を許可します。スケール、デプロイ スロット、プラン変更で送信 IP が変わる場合があります。固定の送信元 IP 制限が必要なら、Azure 側で NAT Gateway などの固定エグレス構成を別途設計してください。App Service からキャッシュの DNS 名を解決でき、インターネット経由の TCP 6380 が許可されていることも確認します。Redis のファイアウォール機能やパブリックアクセス制御は SKU/構成に依存します。必要なアクセス制御が利用できないキャッシュではインターネット公開を避けてください。TLS は通信を暗号化しますが、Redis キーのアクセス制御の代わりにはなりません。

Azure 以外の Redis にアクセスする場合は、既存どおり `RedisConnectionMode=Local` と `RedisConnectionString` を使います。ローカル Redis は標準で平文のまま動作します。App Service 用にキャッシュ接続情報を設定した本番環境では、別の接続先へ誤って接続しないよう `RedisConnectionMode=AzureCache` を設定してください。

## Windows App Service へのデプロイ

1. App Service の OS を **Windows**、スタックを **.NET**、.NET Framework バージョンを **v4.8** にします。
2. 発行ファイルを作成し、ZIP デプロイします。

```powershell
dotnet publish .\RedisPerfdemo.csproj -c Release -o .\publish
Compress-Archive -Path .\publish\* -DestinationPath .\site.zip -Force
az webapp deploy --resource-group <resource-group> --name <app-name> --src-path .\site.zip --type zip
```

3. App Service の **設定 > 環境変数 > アプリ設定** に上記の `RedisConnectionMode`、`RedisHost`、`RedisPassword` を設定します。Azure Cache 用に `RedisConnectionString` を設定する必要はありません。秘密情報をソース、発行プロファイル、コミット対象のファイルに記載しないでください。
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

## Application Insights (任意)

既存の Application Insights リソースの接続文字列を、Windows App Service の **設定 > 環境変数 > アプリ設定** で `APPLICATIONINSIGHTS_CONNECTION_STRING` に設定し、アプリを再起動します。ローカルでは IIS Express の起動前に同名の環境変数を設定します。接続文字列をリポジトリやログへ記載しないでください。未設定または空の場合、アプリの Application Insights SDK はテレメトリを送信しません。初期化に失敗した場合はエラーがアプリケーションの Trace に記録されます。計測データの取り込み・保持には Azure 側の料金が発生する場合があります。

Web API の処理が完了するとカスタムイベント `RedisApiExecution` を送信します。許可リストにある固定の API 操作名 (`operation`)、HTTP メソッド (`method`)、結果分類 (`result`: `success`、`invalid_request`、`not_found`、`redis_rejected`、`unavailable`、`server_error`、`client_error`)、HTTP ステータス (`statusCode`)、所要時間ミリ秒 (`durationMs`) を記録します。未登録の API パスは `unmatched`、未対応メソッドは `OTHER` として扱います。成功・失敗は HTTP ステータスの分類であり、たとえば `added: false` という正常応答の内容までは記録しません。計測は Web API パイプラインを通過したリクエストが対象で、IIS や認証機構によってそれ以前に拒否されたリクエストは対象外です。SDK のバッファリングやアプリ停止によりイベントが失われる場合があります。

Application Insights の Logs で、たとえば次のように確認できます。

```kusto
customEvents
| where name == "RedisApiExecution"
| project timestamp, operation = tostring(customDimensions.operation),
    method = tostring(customDimensions.method), result = tostring(customDimensions.result),
    statusCode = todouble(customMeasurements.statusCode),
    durationMs = todouble(customMeasurements.durationMs)
| order by timestamp desc
```

このアプリの計測はリクエスト URL、クエリ文字列、本文、ヘッダー、Redis のキー・値・フィールド・メンバー、接続文字列、例外内容を送信しません。アプリ側では自動リクエスト・依存関係・例外収集を追加していません。ただし App Service や他のエージェントの自動計測・ログ転送が別途有効な場合、この制限は適用されません。公開前にそれらの設定を確認し、機密情報が収集されないよう無効化または適切に制限してください。

テレメトリの送信内容は外部サービスへ送らないメモリ内チャネルを使い、`dotnet run --project .\tests\TelemetryTests\TelemetryTests.csproj -c Release` で検証できます。

## アクセスパターンの追加

`RedisAccessPatterns` の各クラスは `IDatabase` を受け取り、1 つの Redis データ型の操作を担当します。新しいデータ型や操作を追加するときは同じ形のクラスを作り、ページのイベントハンドラーから呼び出してください。接続の生成とライフサイクル管理は `RedisConnectionProvider` に集約しています。

## 検証

Visual Studio 2022 / .NET Framework 4.8 Developer Pack がある環境では、NuGet パッケージを復元して `RedisPerfdemo.csproj` をビルドできます。Redis サーバーが起動していない場合、PING やデータ操作は接続エラーになります。
