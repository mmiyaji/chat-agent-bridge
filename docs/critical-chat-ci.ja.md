# CABの重要チャット回帰テスト

通常のWindows CIで、外部のチャット・契約済みCLI・有効な認証情報を使わず、重要な通信経路を数分以内に検査します。

- MattermostのループバックHTTP/WebSocketから依頼を受け、CABの実行クラスで固定のオフラインプロセスを起動し、進捗と完了結果が元のスレッドに返ること。
- 接続中に権限を取り消した人の依頼は実行されず、アクセス申請にだけ回ること。承認ボタンからの決定でも権限を再照会し、失効時に拒否すること。
- 再接続後のイベント再配送を処理したことを、後続の別イベントを受けることで確認したうえで、元の依頼の実行が1回だけであること。進捗の更新先も同じであること。
- 専用のTRXを保存し、対象が消えたりスキップされたりした場合はCIを失敗させます。Core / Transportsの行・分岐のCoberturaもテスト結果と一緒に保存します。

ローカル実行（Windows）:
```powershell
dotnet test desktop/ChatAgentBridge.Transports.Tests/ChatAgentBridge.Transports.Tests.csproj -c Release --filter "Category=CriticalChatPR"
```

この検査は運用中のアカウントで実サービスを操作するものではありません。実際のMattermostサーバー、WinUI操作、契約済みAIとの完全E2E、OSやCABの強制終了をまたぐ冪等性、署名済みパッケージ更新の強制中断は引き続き別検証です。コードカバレッジは低下を見つけるための証拠として保存し、今回の変更では最低率を強制しません。リモートのブランチ保護設定は変更しません。
