# Azure Deployment Plan: Application Insights

> **Status:** Approved — Redis profiler implementation

## 1. 概要

既存の ASP.NET Web API 2 / .NET Framework 4.8 アプリに、任意の Application Insights 計測を追加する。既存の Windows App Service を前提とし、Azure リソースの新規作成、変更、デプロイは行わない。

## 2. 要件

| 項目 | 内容 |
| --- | --- |
| 分類 | 既存デモアプリへの機能追加 |
| ホスティング | Windows App Service、ASP.NET (.NET Framework 4.8) |
| 設定 | `APPLICATIONINSIGHTS_CONNECTION_STRING` が設定されている場合のみ送信 |
| 接続先 | 利用者が用意・管理する既存の Application Insights |
| サブスクリプション、リージョン、規模、予算 | 今回リソースをプロビジョニングしないため選択不要。計測には既存リソースの取り込み・保持コストが発生しうる |
| 秘密情報 | 接続文字列をソースに含めない。Redis のキー・値・接続文字列・その他秘密情報を送信しない |

## 3. 検出したコンポーネント

| コンポーネント | 技術 | 場所 |
| --- | --- | --- |
| Web API | ASP.NET Web API 2、Redis 操作 | `Controllers/RedisController.cs`, `WebApiConfig.cs` |
| アプリ起動・終了 | ASP.NET `HttpApplication` | `Global.asax.cs` |
| 接続管理 | StackExchange.Redis、共有接続 | `RedisConnectionProvider.cs` |
| ビルド・発行 | SDK 形式の .NET Framework 4.8 プロジェクト | `RedisPerfdemo.csproj` |

## 4. 方式

Azure へのデプロイや IaC 作成は対象外のため AZD、AZCLI、Bicep、Terraform のプロビジョニングレシピは選択しない。既存 App Service に対して利用者がアプリ設定を追加し、アプリコードから Application Insights SDK を使用する方式とする。

## 5. アーキテクチャと計測設計

1. Application Insights の .NET Framework 対応 SDK を追加し、接続文字列が非空の場合だけ明示的にテレメトリを初期化する。未設定では送信しない。初期化・終了時処理はアプリのライフサイクルに合わせる。
2. Web API の共通処理で、固定の API 操作名、HTTP メソッド、応答ステータス、成否、実行時間、検証失敗・Redis エラーなどの安全な結果分類を記録する。モデル検証エラーや 404、Redis 障害を含む応答を検証する。Redis の内容そのものは記録しない。
3. プライバシーのため、自動リクエスト・依存関係・例外収集に頼らず、許可した情報のみを明示的に送る。URL、クエリ文字列、本文、ヘッダー、例外メッセージ・スタック、Redis キー、値、フィールド、メンバー、接続文字列を送らない。既存の App Service 自動計測等が別途有効な場合は別の経路で情報が収集される可能性があるため、無効化または設定の確認を文書化する。
4. 設定手順、計測項目、無効化方法、コストとセキュリティ上の注意、確認方法を README に記述する。
5. ビルドと既存 Redis API の回帰テストに加え、テレメトリ送信先をテスト用に差し替えて、設定なし・あり、成功・各種失敗、対象外情報の非出力を検証する。実 Azure へのデータ送信確認は認証済みアカウントと接続先がないため対象外とする。

## 6. リソースとクォータ

| 対象 | 作成・変更数 | クォータ検証 |
| --- | --- | --- |
| Azure リソース | 0 | 非該当。既存リソースを利用し、今回プロビジョニングしない |

## 7. 実行・検証チェックリスト

- [x] 既存アプリ、ホスティング、設定の分析
- [x] 収集する情報と秘密情報除外の設計
- [x] ユーザー承認
- [x] SDK と任意設定の初期化・終了処理
- [x] Web API の安全な実行結果計測
- [x] README とテストの追加
- [x] 未設定・設定済み・エラー・秘密情報除外・既存 API の検証
- [x] 検証結果を記録

### 検証結果

- `dotnet run --project .\tests\TelemetryTests\TelemetryTests.csproj -c Release`: メモリ内チャネルで未設定・設定済み、成功、400/404/409/503、予期しない例外およびリクエスト内の機密情報非出力を検証。
- `dotnet publish .\RedisPerfdemo.csproj -c Release -o .\publish --no-restore`: ビルド・発行に成功。
- IIS Express とローカル Redis を使用し、Application Insights 未設定およびローカルテスト用接続文字列設定時の両方で `tests\api-smoke.ps1` と既存ページの表示を確認。NuGet 依存関係の変更に伴う .NET Framework アセンブリのバインディングリダイレクトも確認。
- IIS Express のテレメトリ送信先をローカル専用の HTTP 受信器に向け、実際に `RedisApiExecution` と実行時間が届き、クエリ・ヘッダーに含めたテスト用秘密文字列がペイロードにないことを確認。
- Azure へのデータ送信・Azure 上の設定やデプロイは対象外であり未実施。
- `azure-validate` は IaC デプロイ用レシピの検証を要求したが、本作業ではレシピや Azure リソースのプロビジョニングがないため、その工程は適用せず完了扱いにしていない。

## 8. 変更対象

`RedisPerfdemo.csproj`、アプリ初期化、Web API 共通処理、新規テレメトリ実装・テスト、`README.md`。必要に応じてアプリ構成を調整する。リソース定義、Azure 上の設定変更、デプロイは行わない。

## 9. 次のステップ

アプリの変更とローカル検証は完了。Azure 上の設定やデプロイは利用者が別途判断する。

---

## 10. 追加計画: Redis command timing dependencies

**状態:** ユーザー承認済み。実装・ローカル検証完了。

### 目的と範囲

Azure Cache for Redis 接続を含む既存 ASP.NET Web API 2 / .NET Framework 4.8 アプリで、既存の Microsoft.ApplicationInsights SDK 2.x と StackExchange.Redis の `RegisterProfiler` / `ProfilingSession` を使い、Redis command ごとの安全な実行時間を `DependencyTelemetry` として送る。既存の `RedisApiExecution` custom event は維持する。OpenTelemetry は追加しない。Azure リソースの変更・デプロイは行わない。

### 設計

1. 共有 `ConnectionMultiplexer` の生成時に profiler callback を一度だけ登録し、TLS・`SslHost`・証明書検証・アクセスキー設定を含む既存接続オプションは変更しない。
2. Application Insights が有効な Redis Web API 要求にだけ `BeginRequest` で新規 `ProfilingSession` を作り、その要求の `HttpContext.Items` に保存する。StackExchange.Redis の callback は実行中の `HttpContext` にある open session だけを返す。非 HTTP 処理、未設定時、対象外ルートでは `null` を返し、プロセス共有の session map を作らない。
3. `EndRequest` で session を原子的に close してから `FinishProfiling()` を一度呼ぶ。各要求は別 session とし、close 済み session を再利用しない。ASP.NET の async logical context を利用し、ThreadStatic や thread pool thread ID を使わない。現 API の Redis 操作は await 完了後に応答する。EndRequest 後の遅延操作や非 HTTP 作業は計測対象外。
4. 1 要求あたり session に受け付ける profiler callback は最大 64 command とし、上限後は `null` を返す。これによりリクエスト当たりの session command 数と送信 dependency 数を制限する。Telemetry SDK の接続文字列未設定時は session を作らず profiler callback も無効にする。
5. 各 completed command を Application Insights SDK 2.x の `DependencyTelemetry` に変換する。計測するのは固定 Type/Target、許可リストで正規化した Redis command verb、command 開始時刻、総時間と安全な queue/send/response/completion timing のみ。未知 command は `OTHER` とする。`Data`、Redis endpoint、DB 番号、flags、詳細 statement、command 引数、キー、値、接続文字列、例外内容は送信しない。Profiling API が個別結果の成功・失敗を提供しない場合は成功フラグを推測しない。
6. 結果送信は Redis command callback 内ではなく要求終了時に行い、既存 custom event を引き続き記録する。各 dependency を `TrackDependency` で SDK に渡し、要求ごとにネットワーク送信を強制する `Flush()` は呼ばない。telemetry mapping を専用関数へ分け、メモリ内 test channel と fake profiled command でフィールドと機密情報非出力を検証する。request isolation、async flow、non-HTTP/null session、64 件上限、Finish 後の再利用拒否もテストする。
7. README に計測内容、件数上限、無効化条件、遅延/非 HTTP 操作の対象外、データ除外を記述する。
8. 各 Redis API 要求に安全な固定名の `RequestTelemetry` を作成し、request-scoped operation ID と request ID をカスタムイベント・Redis dependency に明示的に設定する。共有 `TelemetryClient.Context` は変更しない。要求 URL は設定せず、request、event、dependency が正しい親子関係にあることを複数同時要求のテストで確認する。

### 検証

- .NET Framework 4.8 Release build と既存のテレメトリ・Redis API テスト。
- 決定的な fake `IProfiledCommand` → `DependencyTelemetry` mapping、2 要求の分離、async context 継承、非 HTTP と未設定の無効化、session close と上限、許可外データがテレメトリへ出ないことを確認。
- Azure 実 endpoint は不要。既存 TLS 設定は回帰テストするが Azure デプロイや実 Azure 接続はしない。

### 承認チェックリスト

- [x] 上記の SDK 2.x profiler integration 計画をユーザーが承認
- [x] 承認後にのみコード、テスト、README を変更
- [x] 実装後に検証結果を追記

### 検証結果

- `dotnet run --project .\tests\TelemetryTests\TelemetryTests.csproj -c Release`: 成功。依存関係 telemetry の安全な command/timing mapping、未設定時の無効化、別々の request session、async flow、非 HTTP/対象外 route、64 command 上限、終了済み session の拒否、機密情報の非出力を確認。
- `dotnet publish .\RedisPerfdemo.csproj -c Release -o .\publish --no-restore`: 成功。
- `git diff --check`: 成功。
- Azure 実 endpoint、デプロイ、および Azure 側設定変更は実施していない。

## 11. 追加計画: request/dependency correlation

Redis dependency と custom event が、別 `TelemetryConfiguration` を使う場合でも要求単位で一貫して相関されるようにする。API 要求開始時にランダムな operation ID と request span ID を持つ `RequestTelemetry` を生成し、ルート名と正規化済み HTTP method のみ記録する。URL やクエリ情報は設定せず、共有 `TelemetryClient.Context` は変更しない。要求ごとのスコープから `operation_Id` と request `Id` を各 custom event/dependency の `Context.Operation.Id` / `ParentId` に明示する。要求終了時に request telemetry を一度だけ送信する。

検証では二つの同時要求を非同期に実行し、request ID/operation ID が別々であること、各 custom event と dependency の親が自分の request のみを指すこと、URL や機密値が送信項目にないことを確認する。

**状態:** 実装・ローカル検証完了。

**検証結果:** `dotnet run --project .\tests\TelemetryTests\TelemetryTests.csproj -c Release` 成功。二つの同時要求それぞれについて RequestTelemetry、custom event、Redis dependency の operation ID と parent ID の対応、および request URL・Redis endpoint/command データの非出力を確認。`dotnet publish .\RedisPerfdemo.csproj -c Release -o .\publish --no-restore` 成功。`git diff --check` 成功。Azure 実 endpoint・デプロイは未実施。

## 12. 追加計画: Redis 接続設定の標準化

**状態:** 実装・ローカル検証完了。Azure リソースの変更・デプロイは行わない。

- Azure 専用の `RedisConnectionMode` / `RedisHost` / `RedisPassword` 分岐を削除し、全接続先で StackExchange.Redis 標準形式の `RedisConnectionString` を使う。
- 接続値の優先順位は既存どおり環境変数 `RedisConnectionString`、次に `Web.config` の `appSettings`。どちらも空または未設定なら、localhost へ暗黙接続せず設定エラーで fail-closed とする。
- ローカル例は `localhost:6379,abortConnect=False`、Azure Cache 例は `host:6380,password=<key>,ssl=True,abortConnect=False,connectRetry=3` とする。TLS 証明書検証は StackExchange.Redis/.NET の既定動作を維持し、TLS 無効化や平文へのフォールバックを設けない。
- README に旧 Azure 専用設定から `RedisConnectionString` への移行方法と互換性の境界を明記する。`RedisPassword` 等の分割設定からは自動移行しない。
- 接続文字列の解析、設定優先順位、不足時の fail-closed、TLS 設定を unit test で検証し、既存 Application Insights/profiler 相関テストと .NET Framework 4.8 発行を実行する。変更は commit/push しない。

**検証結果:** `dotnet run --project .\tests\TelemetryTests\TelemetryTests.csproj -c Release` 成功。環境変数優先、appSettings fallback、不足設定時の fail-closed、ローカル接続文字列、Azure Cache TLS/port/access key/retry の標準 parser 動作、既存 telemetry/profiler 相関 tests を確認。`dotnet publish .\RedisPerfdemo.csproj -c Release -o .\publish --no-restore` 成功。`git diff --check` 成功。変更は commit/push していない。実 Azure 接続・デプロイは未実施。

**次のステップ:** なし。Azure リソースの変更・デプロイは対象外。

## 13. 追加計画: Redis String access simulator

**状態:** 実装・ローカル検証完了。クラウドリソース変更・デプロイ・commit/push は行わない。

- 既存 Web Forms の画面に、最初のパターンとして String `SET` / `GET` の交互アクセスを追加する。UI から実行時間を選び、開始・停止できる。
- 既定で1秒ごとに1サイクル (SET、GET) とし、実行時間は5～60秒に制限、アプリプロセスあたり同時実行は1つ。操作の種類、成否、応答時間、進行状態をブラウザーで短い間隔でポーリングし表示する。
- 入力された Redis キーは受け付けず、実行ごとのランダムな `redisperfdemo:simulation:<id>` キーと実行専用のランダムなテスト値を使用し、終了/停止時に best-effort で削除する。既存の共有 `ConnectionMultiplexer` を使用する。
- Background task は ASP.NET hosting lifetime に結び付け、明示的停止と AppDomain 停止時の cancellation を扱う。ブラウザーを閉じても、選択時間または上限到達までサーバー側で継続する。プロセス内状態のみなので recycle で失われ、スケールアウト時は各インスタンスで独立し、分散ロックは提供しない。
- App Insights は共有設定/TelemetryClient を再利用し、simulation operation の種類・成否・時間のみ記録する。キー、値、接続情報、URL は送信しない。既存 API の無認証リスクを明記し、App Service Authentication/ネットワーク制限の必要性と、低頻度・単一実行上限を説明する。
- パターン実行、停止、重複開始、最大時間、イベント履歴の制限と機密情報非出力を fake store でテストし、.NET Framework 4.8 build と既存 telemetry tests を実施する。可能ならローカル Redis と IIS Express で API/UI を確認する。

### 検証結果

- `dotnet run --project .\tests\TelemetryTests\TelemetryTests.csproj -c Release`: 成功。SET/GET/DEL、停止、重複開始防止、クールダウン、5～60秒の入力境界、エラー分類、128件の履歴上限、request 相関、キー/値/秘密情報のテレメトリ非出力を確認。
- `dotnet publish .\RedisPerfdemo.csproj -c Release -o .\publish-simulator`: 成功。
- IIS Express smoke check: 発行ページが200で表示され、シミュレーター UI が含まれること、および無効な実行時間の start API が400を返すことを確認。
- ローカルに Redis サーバーがないため、実 Redis 接続と実データを使う操作確認は未実施。Azure デプロイ、クラウドリソース変更、commit/push も未実施。
- `git diff --check`: 成功。

## 14. 追加計画: Redis Hash access simulator

**状態:** 実装・ローカル検証完了。クラウドリソース変更・デプロイ・commit/push は行わない。

- 既存のシミュレーション UI のパターン選択肢に `hash-read-write` を追加し、現在の `string-read-write` は挙動を維持する。
- 共通の実行時間（5～60秒）、開始クールダウン、プロセス内同時1件、開始/停止・状態ポーリングを維持する。Hash パターンは実行ごとのランダム専用 Redis key と実行専用 field/value で HSET/HGET を繰り返し、各キーに5分TTLを設定し、停止・完了時に DEL を試みる。
- 結果は `HSET`/`HGET`/`DEL` 操作名、成功/失敗、応答時間、固定エラー分類を既存 UI/API で表示する。App Insights には固定パターン名と Redis command、結果、時間、許可された固定エラー分類のみを送信し、キー/field/value/接続情報/例外内容は送信しない。
- fake store tests で既存 String 動作への回帰、Hash HSET/HGET/DEL、停止・重複開始・入力境界・クールダウン、誤読/書き込み失敗、telemetry 相関とプライバシーを確認する。README に選択・API 入力・挙動を追加する。
- .NET Framework 4.8 Release tests/publish と IIS Express UI/API smoke check を実施する。実 Redis が使用可能なら接続確認し、不可能なら未検証と明記する。

### 検証結果

- `dotnet run --project .\tests\TelemetryTests\TelemetryTests.csproj -c Release`: 成功。String の既存 SET/GET/DEL 回帰、Hash の HSET/EXPIRE/HGET/DEL、停止、重複開始、クールダウン、5～60秒境界、読み取り不一致、TTL設定失敗、履歴上限、request 相関、キー/field/value/秘密情報の非出力を確認。
- `dotnet publish .\RedisPerfdemo.csproj -c Release -o .\publish-hashsim`: 成功。
- IIS Express smoke check: ページ200、Hash選択肢表示、未対応パターンの start API が400を返すことを確認。ブラウザー JavaScript の構文検査も成功。
- ローカル Redis server がないため、実 Redis 接続/Hashデータの読み書きは未検証。Azure変更・デプロイ、commit/push/PR は未実施。
- `git diff --check`: 成功。

## 15. 追加計画: 実行時間を最大60分に拡張

**状態:** ユーザー承認済み。実装・ローカル検証完了。クラウドリソース変更・デプロイ・commit/push/PR は行わない。

- 既存 String/Hash パターン、約1秒間隔、停止・状態表示、開始クールダウン、同一プロセス内の同時1実行を維持する。UI の時間選択肢を5秒、10秒、30秒、1分、2分、5分、10分、30分、60分とし、API は5～3,600秒を受け付ける。
- Redis key TTL は指定時間に5分の安全余裕を加え、実行中に期限切れにならないようにする。終了・停止・失敗時は削除前に5分 TTL への短縮を試みてから DEL を行い、cleanup が失敗しても孤立キーを有限期間にする。Hash の初回 TTL と失敗時再試行も同じ期限方針に合わせる。
- 既存の操作履歴上限128件を維持する。実行時間上限と1秒以上のサイクル待機に基づくサイクル上限を明示して、1回の実行の操作数・per-operation telemetry 数が有限であることを保証しテストする。
- README に時間選択とAPI境界、TTL/cleanup動作を記載する。App Service recycle、インスタンス分散、長いRedis操作等により指定時間の完走や状態維持を保証できない制約を説明する。
- テストでは5/3,600秒の受理、4/3,601秒の拒否、String/Hash回帰、TTL余裕とcleanup短縮、履歴/telemetry上限、停止・機密情報保護を検証する。Release tests/publish とIIS smokeを実施し、実Redisがなければ未検証とする。

### 検証結果

- `dotnet run --project .\tests\TelemetryTests\TelemetryTests.csproj -c Release`: 成功。5秒/3,600秒の受理と4秒/3,601秒の拒否、String/Hash動作、65分の最大TTLとcleanup時5分への短縮、128件の履歴上限を確認。最大Hash実行を仮想時間で完走させ、3,600 cycle、7,203 operation telemetry event（HSET 3,600、HGET 3,600、EXPIRE 2、DEL 1）を確認。
- `dotnet publish .\RedisPerfdemo.csproj -c Release -o .\publish-duration --no-restore`: 成功。
- IIS Express smoke check: ページHTTP 200と60分選択肢、3,600秒開始・停止、3,601秒のHTTP 400を確認。
- ローカル Redis 接続を使った実操作確認: String 5秒実行で12/12成功（SET/GET各5回、cleanup EXPIRE/DEL）、Hash 5秒実行で13/13成功（HSET/HGET各5回、初回とcleanup EXPIRE、DEL）。両方とも最終状態 completed。Azure Cache 接続・Azureデプロイは未実施。
- `git diff --check`: 成功。変更はcommit/push/PRしていない。

## 16. 追加計画: 接続中 Redis サーバー情報の表示

**状態:** ユーザー承認済み。実装・ローカル検証完了。Azureリソース変更・デプロイ・commit/push/PRは行わない。

### 目的と範囲

既存ASP.NET Web Forms / Web API 2、.NET Framework 4.8アプリの画面から、接続中Redisサーバーの接続状態と安全に許可した情報を確認できるようにする。既存String/HashシミュレーターおよびRedis APIの動作は維持する。

### 計画

- 専用の読み取りAPIと画面表示を追加し、接続先ホスト/ポート、接続状態、TLS有効/無効、およびサーバーから取得可能な最低限の情報を明示的なフィールド許可リストで返す。
- `ConfigurationOptions`、接続文字列、`IServer`全体、Redis INFO応答、例外内容を直列化・表示・ログ/テレメトリ送信しない。パスワード等の秘密値は出力しない。エラーは秘密を含まない固定分類とし、画面ではテキストとして描画する。
- 未接続、INFO取得失敗、対象サーバー情報の未対応を区別して表示し、INFO権限がない場合の制約をREADMEへ記載する。
- 接続状態、フィールド許可リスト、秘密情報非出力、エラー経路、および既存シミュレーター回帰をテストする。可能ならIIS ExpressとローカルRedisで確認する。

### 承認

- [x] 上記の設計と範囲をユーザーが承認

### 実装と検証結果

- `GET /api/redis/server-info` とホーム画面の更新ボタンを追加。ホスト/ポート、接続状態、TLS、Redisバージョン、モード、役割、uptime、接続クライアント数のみ許可し、INFO値はenum/numeric/versionで検証。接続情報・INFOを画面へ出す際は`textContent`を使用。
- StackExchange.Redisの`allowAdmin`が無効ならINFOコマンドを実行せず、接続/TLS/host/portを保ったまま詳細を`unavailable`として返す。INFOの拒否・非対応も同じ安全な状態にし、接続不能時は固定内容のHTTP 503を返す。接続文字列・パスワード・例外内容は画面/API応答/ログ/テレメトリに含めない。
- READMEにAPIと表示項目、INFO権限、および本番で`allowAdmin=True`を安易に有効化しない注意を記載。
- `dotnet run --project .\tests\TelemetryTests\TelemetryTests.csproj -c Release`: 成功。INFO許可リスト、未知/不正値の除外、秘密値・接続情報除外、未接続/INFO不可の状態、固定503応答、既存シミュレーター回帰を確認。
- `dotnet publish .\RedisPerfdemo.csproj -c Release -o .\publish-server-info --no-restore`: 成功。
- IIS Express + ローカルRedis (`allowAdmin`既定無効): ページ/API HTTP 200、接続済み、TLS無効、localhost:6379、INFO詳細unavailableを確認。例外メッセージやスタックトレースは応答に含まれない。
- IIS Express + ローカルRedis（テストプロセス内のみ`allowAdmin=True`）: INFO詳細available、Redis 6.0.16、standalone/master、uptime、client数を取得し、禁止フィールドが応答にないことを確認。
- IIS Express + ローカル未使用ポート: APIがHTTP 503と固定の安全なJSONを返し、例外内容・スタックトレース・接続設定を返さないことを確認。
- Azure Cache固有のINFO/ACL挙動とAzureデプロイは未検証。変更はcommit/push/PRしていない。
