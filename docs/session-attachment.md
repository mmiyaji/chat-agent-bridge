# 既存セッションの使い方 / Continue an existing CLI session

## 日本語

この機能は、同じWindows PCのターミナルで始めた対話型の **Claude Code CLI** と **Codex CLI** の会話が対象です。CABの「エージェント設定」で使うCLIを選びます。Codexの場合は「実行中の操作許可・質問を画面で受け取る（Codex専用）」をオンにしてください。会話を最初に始めたターミナル側で特別な設定をする必要はありません。

**Qwen Codeの試用対応：** この候補版では、同じPCの **Qwen Code 0.29.6** で記録された会話も選べます。CABは新しい会話を作らず、元のIDと履歴に追記します。元のCLIを閉じ、CABで使っている間は別のターミナルやスクリプトで同じ会話を開かないでください。CABは検出できる起動中のセッションを拒否しますが、Qwen Codeがすべての外部書き込みを止めるわけではありません。実行権限はQwen Codeの設定に従います。

### PCで再開する

1. CABの **手動で実行 → CLIの続きから開く** で、表示中の作業フォルダーの会話を選びます。見つからなければ「フォルダー変更」で元の作業フォルダーを開きます。
2. 元のCLIを閉じ、続きの依頼を書いて「実行」を押します。チャットには接続しません。

PCでの再開とDMへの接続のどちらでも、一覧では会話名の下に更新日時と短いセッションIDが表示されます。同じ名前の会話はこの情報で見分けてください。

### 1対1 DMで続ける

Mattermost、Slack、DiscordでCABへの個別DMを許可し、依頼するユーザーをCABの「許可ユーザー」に追加しておきます。グループDMと共有チャンネルからは接続できません。

1. Botとの1対1 DMに、`!cab attach` または先頭にBotをメンションした `@ボット名 attach` を**新しいメッセージ**として投稿します。
2. PCのCABで **チャット → 依頼を確認** を開きます。通知を見逃した場合はサイドバーのバッジが目印です。依頼者と接続先を見て、信頼するフォルダーか、その配下の会話を選びます。元のCLIを閉じて「このDMに接続」を押します。
3. **Mattermost・Slack**では依頼と同じスレッドに返信します。**Discord**では元の接続依頼を選び、「返信」で続けます。DiscordのDMに新しいメッセージを投稿すると、つないだ会話には入りません。

依頼は10分で失効します。リストに会話がない場合は、選択中のCLIと、元の作業先が信頼するフォルダーの範囲内かを確認してください。フォルダーの許可はPCで管理し、既定の作業フォルダーを変える必要はありません。CLIが入力待ちでも、再開前に元のCLIを閉じてください。

接続しただけでは実行せず、過去のメッセージをチャットに投稿しません。以降の回答が過去の会話を参照することはあります。接続先の相手がその内容を見てもよいときだけ承認してください。CABの実行・結果共有の設定はそのまま適用されます。

## English

You can resume interactive **Claude Code CLI** or **Codex CLI** conversations started in a terminal on the same Windows PC. Select the CLI in CAB’s agent settings. For Codex, turn on **Review tool permissions and questions on this PC (Codex only)** to enable App Server. The terminal that originally started the conversation does not need special settings.

**Qwen Code preview:** This build can also continue a conversation recorded by **Qwen Code 0.29.6** on the same PC. CAB appends to the original ID and history instead of creating a copy. Close the original CLI and do not open the same session in another terminal or script while CAB is using it. CAB checks for detected running sessions, but Qwen Code cannot lock out every external writer. Execution uses your Qwen Code permission settings.

### Resume on the PC

1. Choose **Run manually → Open a CLI session**. Pick a conversation from the displayed working folder. Use **Change folder** if it was started elsewhere.
2. Close the original CLI, enter your follow-up and select **Run**. This does not connect the conversation to chat.

Both pickers show the last update and a short session ID beneath the conversation title. Use these details to tell apart conversations with the same title.

### Continue in a one-to-one DM

Enable individual DMs for Mattermost, Slack, or Discord and add the requester to CAB’s **Allowed users**. Group DMs and shared channels cannot attach local sessions.

1. Send `!cab attach` or a leading bot mention followed by `attach` as a **new message** in your one-to-one DM with the bot.
2. In CAB on the PC, open **Chat → Review request**. If you miss the notification, look for the Chat badge. Check the requester and destination, select a conversation in a trusted folder or its subfolders, close the original CLI and choose **Connect to this DM**.
3. In **Mattermost or Slack**, reply in the same thread. In **Discord**, use **Reply** on your original connection request. A new standalone Discord DM does not use the attached session.

Requests expire after ten minutes. If a session is missing, check the CLI selected in CAB and whether its working folder is trusted. Manage trusted folders on the PC. Connecting a session does not change the default working folder. Close the original CLI before resuming even if it is idle.

Connecting does not run a turn or post earlier messages. Later replies may refer to the earlier conversation, so only approve a destination where that information can be shared. CAB’s existing execution and sharing settings still apply.
