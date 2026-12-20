# Azure Deployment Plan: Application Insights

> **Status:** Ready for Validation — 実装・ローカル検証済み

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
