# Microsoft Store初回申請の下書き

2026-10-28にPartner Centerで登録しました。審査への提出・一般公開は実施していません。

- 製品名：Chat Agent Bridge
- Store ID：`9N1LZK25FSGR`
- 申請：Submission 1
- 初回提出パッケージ：`mmiyaji.ChatAgentBridge` / `1.0.0.0` / x64・ARM64
- 更新準備：`1.1.0.0` のx64・ARM64 `.msixupload` をローカルで作成・検証済み。Partner Centerへの登録・提出は未実施。
- [Partner Centerの製品概要](https://partner.microsoft.com/ja-jp/dashboard/products/9N1LZK25FSGR/overview)

## 保存・確認できた項目

- 価格：基本価格0（無料）で下書き保存。市場は既定の全市場。
- プロパティ：「開発者ツール／ユーティリティ」、個人情報の使用あり、生成AI機能あり。
- プライバシーポリシー：GitHubの現行英語文書。サポートはGitHub Issues。
- Windowsユーザー単位で暗号化された設定を含むため、OneDriveへの自動バックアップの宣言はオフ。
- Store掲載情報：日本語・英語。各言語の説明、短い説明、主要機能4件、実機スクリーンショット4枚、開発元・権利表記を保存。「完了」を確認。
- Mattermost と Slack の実行中・完了画面をまとめた日英の合成画像を `docs/assets/store-screenshots/{ja,en}/chat-service-flow.png` に追加。2560×1440 PNGでサイズ要件を満たす。実画面はすべて表示されるよう再確認済み。Partner Centerには未アップロード。
- Partner Centerには2026-10-24撮影の旧画像を保存。ローカルのREADME・ホームページ・ストア用画像は2026-11-08に現行UIで更新し、1.1.0で変わったMattermost設定画面の日英画像も11-09撮影の実画面に更新（`docs/assets/store-screenshots/{ja,en}/`）。新画像は隔離したデモプロファイルの架空トークン（マスク表示）とローカルテスト接続先を使う。Partner Centerの下書きは再アップロードするまで旧画像のまま。スクリーンショットは寸法・形式・容量を検査済みで、掲載内容の目視確認は提出前に行う。
- 既存の「システム構成と依頼の流れ」図を、スマートフォン／ブラウザーからのBotメンション、Bot専用アカウントの推奨、CLIの別途インストールが分かるよう日英で更新（[編集元SVGとプレビュー](assets/overview/README.md)）。初回起動時のウィザードとREADMEで使用。Partner Centerには未アップロード。
- パッケージ：x64・ARM64をアップロードし、両方の `Validated` とパッケージ項目の「完了」を確認。
- 対象デバイスはWindowsデスクトップのみ。将来のデバイスファミリーへの自動提供はオフ。
- 公開オプション：「[今すぐ公開]を選択するまで、この提出物を公開しない」を選択・保存。

## 年齢区分・審査説明の登録

- 年齢区分の全質問に回答し、プレビューを確認。公開元の方針としてヌード・報道価値を逸脱する実際の露骨な暴力の公開は許可しないと回答。自動内容判別やチャットモデレートがあるとは申告していない。保存済みのグローバルIARCは12+、ESRBはTeen。IARC規約への同意・成人である本人宣言・保存は本人が完了し、保存済みレーティング画面を確認。
- 追加のテスト情報：審査用説明を保存し、再読込後も本文が残ることを確認。資格情報は登録していない。
- 申請概要で「送信して認定を受ける」ボタンが有効になったことを確認。ボタンは押していない。

## 未完了の項目

- Store経由のインストール・更新・通知ボタン・CLI実行の実機検証、認定・審査への提出。

## 保存済みの審査担当者向け説明

Chat Agent Bridge is a native Windows desktop utility that connects a user's installed AI agent CLI to Slack, Mattermost or Discord. It requires runFullTrust to launch the CLI selected by the user and to read and write within user-selected working folders. It runs as the current Windows user and does not request administrator elevation.

No account or CLI is required to open the app. On first launch, review the introduction and policies, then choose to configure the app later. General, agent settings, chat settings, history, About and the diagnostics pages can be inspected without chat credentials. To test CLI diagnostics, select an installed supported CLI and an existing trusted working folder, then run the CLI check. Live AI requests require that CLI's own authentication and service entitlement. Chat connectivity requires a bot configured in a supported chat service. No credentials are embedded in the package.

Requests are restricted by allowed-user and conversation settings. The default request mode requires approval when starting a conversation. Sharing result text and uploading generated files require confirmation by default. The Store build uses Store updates rather than replacing installed files through the portable ZIP updater. Optional portable notification-package setup is hidden in the Store build. The app does not install agent CLIs or silently elevate their permissions.

The publisher does not permit using this app to publish nudity or gratuitous graphic real-world violence. This is a usage policy, not an automatic content-filter guarantee: the app does not contain a content classifier or chat moderation service. Allowed-user restrictions and approval controls are provided.

The product is an unofficial alternative for environments where the AI provider's official remote-control feature cannot be used. AI subscriptions and service charges are separate. The app does not require a Chat Agent Bridge account. Contact mail@ruhenheim.org if additional test access is required. Existing users' bot tokens and AI logins are not supplied.

## 1.1.4用 Microsoft Store 掲載文案（未登録・未提出）

この案は、以下の変更を含む Store パッケージを検証したうえで使用します。ポータブル版専用の更新・復旧変更は Store の「このバージョンの最新情報」には含めません。OpenClaw との比較は紹介サイトの FAQ に置き、Store 本文は本製品の用途と必要な設定に絞ります。

### 日本語

**短い説明**

いま使っている Windows の AI エージェント CLI を、利用が許可されているチャットにつなぐ。

**説明**

Chat Agent Bridge は、Slack・Mattermost・Discord からの依頼を、Windows PC にインストール済みの Codex や Claude Code などへ渡します。指定した作業フォルダーと CLI の認証はそのままに、依頼の受付から結果の返信までを追加できます。

- PC 上のエージェントと、依頼を受け付けるユーザー・会話を指定できます。
- 実行前に確認する条件や、結果を共有する方法を選べます。
- PC からチャットサービスに接続するため、公開 URL やルーターのポート開放は不要です。

利用には、セットアップ済みの CLI、対応サービスの Bot 設定、稼働中の Windows PC が必要です。

**このバージョンの最新情報**

- チャット接続の設定画面から接続を開始できるようにし、変更後に再接続が必要な場合の案内を改善しました。
- 一時的な接続断から復旧したときに、元のスレッドへの進捗投稿を再開する処理を改善しました。
- ウィンドウが狭いときに会話一覧と会話の詳細を切り替えやすくしました。

### English

**Short description**

Connect the AI agent CLI you already use on Windows to an approved chat service.

**Description**

Chat Agent Bridge passes requests from Slack, Mattermost, or Discord to an existing Windows CLI such as Codex or Claude Code. Add chat-based requests and replies while keeping the CLI sign-in and the working folder you choose.

- Choose the agent that runs requests, and which users and conversations can submit them.
- Set when requests need approval and how results are shared.
- Your PC connects out to the chat service. No public URL or router port forwarding is needed.

Requires a configured agent CLI, a bot for a supported chat service, and a running Windows PC.

**What's new in this version**

- Start a chat connection from its settings screen and get clearer guidance when changes require reconnecting.
- Improved resuming progress messages in the original thread after a temporary disconnection.
- Navigate more easily between the conversation list and its details in a narrow window.

### 審査担当者向け説明の訂正（上の過去の登録文は履歴）

現行の初期値では、許可ユーザーの対象会話からの依頼は PC 側で都度承認せずに実行され、結果本文は元のスレッドへ自動共有されます。ファイル添付の確認は別設定で、初期値は毎回確認です。依頼承認・本文共有・添付承認はそれぞれ変更できます。次回申請では旧文中の既定値に関する説明を次の文に差し替えます。

> Requests are restricted by the configured users and conversations. By default, requests from allowed users in eligible conversations run without a local approval prompt, and result text is posted to the original thread. File uploads require approval by default. Request approval, result sharing, and file-upload approval can be configured separately.

## 1.1.0用Store掲載説明案（Partner Center未登録）

### 日本語

Chat Agent Bridgeは、Slack・Mattermost・Discordの依頼をWindows PC上のCLIエージェントへ渡して実行するアプリです。

AIエージェントの提供元が公式デスクトップアプリなどを通じてリモート操作機能を提供している場合は、そちらの利用を推奨します。本アプリは、公式機能を利用できない環境での代替手段です。

初期値は「許可ユーザーは確認なし」です。許可ユーザーの依頼はPCでの確認なしに実行し、許可されていないユーザーの投稿は実行しません。「会話ごとに最初の依頼を確認」「毎回確認」も選べますが、PCでの承認が増えるため外出先から使いにくくなります。

**システム構成とアカウントの役割**

依頼者は自分のSlack・Mattermost・Discordアカウントから依頼します。Bridgeはチャットサービスが示す投稿者IDを許可リストと照合し、設定された会話の承認を確認します。

エージェント用Botアカウントはチャットとの接続とメッセージ送受信に使います。依頼の受信、進捗・承認・結果の投稿を行いますが、AIサービスにはログインせず、CLIの認証情報も持ちません。BotトークンはWindowsユーザー単位で暗号化して保存します。

BridgeはWindows PC上で選択されたCLIを、指定された信頼する作業フォルダー内で起動します。CLIは自身に設定されたAIサービスのアカウントで通信します。許可ユーザーからの依頼は、PC側のCLI権限とAIサービスの利用枠を使います。依頼の開始承認と、CLIが個々の操作を行う権限は別々に設定します。

実行結果は元のスレッドへ戻ります。既定では実行結果をBotが元のスレッドへ自動で投稿します。

### English

Chat Agent Bridge passes requests from Slack, Mattermost or Discord to an AI agent CLI on the user's Windows PC.

Prefer remote control offered through the AI agent provider's official desktop app or another official client when available. This app is an alternative for environments where that feature is unavailable.

We recommend “Confirm the first request in each conversation” so users can review the requester and request on the PC and catch unexpected users or unintended requests before execution. Keep allowed-user restrictions enabled too.

**System and account roles**

The requester sends a message from their own Slack, Mattermost or Discord account. Bridge checks the sender ID supplied by the chat service against its allowlist and applies the configured conversation approval policy.

The dedicated agent bot account connects Bridge to chat and carries messages. It receives requests and posts progress, approval prompts and results, but it does not sign in to an AI service or hold CLI credentials. The bot token is encrypted for the current Windows user.

Bridge launches the selected CLI on the Windows PC in a configured trusted workspace. The CLI connects with the AI service account configured in that CLI. Requests from allowed users use the PC's configured CLI permissions and AI service quota. Approval to start a request and the CLI's permission to perform individual actions are separate controls.

Results return to the original thread. By default, the bot posts results automatically in the original thread.

## 1.2.0用 Microsoft Store 更新文案（未登録・未提出）

### 日本語

Claude CodeやCodexで始めた会話を、CABで再開したり、Mattermost・Slack・Discordの1対1 DMで続けたりできます。Qwen Codeも試用対応しました。チャットの接続先を選びやすくし、保存済みの会話も探しやすくしました。

### English

Resume a Claude Code or Codex conversation in CAB, or continue it in a one-to-one Mattermost, Slack, or Discord DM. Qwen Code support is also available as a preview. It’s easier to choose a chat service and find saved conversations.
