# Windows実機テスト計画

この環境ではWindows WASAPIとWDKを実行できないため、次のゲートをWindows実機で通してから「完成版」とします。

## A. ビルドと静的検証

- `dotnet restore`, `dotnet build -c Release`, `dotnet test -c Release` が警告0で成功
- x64 self-contained publishの起動
- ARM64 publishのビルド（実機確認は別ゲート）
- JSONプロファイルの往復一致

## B. 機能

1. マイク→スピーカー
2. マイク→スピーカー + VB-CABLE Inputへの分岐
3. マイク + システムloopback→1出力へのミックス
4. 2入力→2出力の同時動作
5. 経路ミュート、-6 dB、+6 dB
6. デバイス抜去、既定デバイス変更、スリープ復帰
7. 1時間連続動作で無音化、ハング、メモリ増加がない

## C. 遅延・安定性

オーディオインターフェースの出力を入力へ物理ループし、インパルス相互相関で往復遅延を測ります。画面表示値ではなく録音波形を正とします。

| 条件 | 受入目標 |
|---|---|
| 48 kHz、低遅延共有モード対応機 | 実測往復 15 ms以下を目標 |
| Audio Ayatori追加処理 | 1 audio quantum以下 |
| 10分、CPU通常負荷 | dropout 0 |
| 10分、CPU 80%負荷 | dropout率 0.01%未満、診断に記録 |
| 2系統独立クロック、1時間 | 音飛びなし、バッファが上限へ張り付かない |

遅延が目標を外れた場合は、Capture、Mixer、Render、物理機器の各区間をETW/WPAで切り分けます。Bluetoothは別カテゴリーとして数値目標から外します。

## D. 互換性マトリクス

- Windows 10 22H2 x64
- Windows 11 24H2 / 25H2 x64
- Windows 11 ARM64
- Realtek HDA、USB Audio Class 2、代表的ASIO機器（WASAPI経由）
- VB-CABLE Pack45、CABLE A/B、VoiceMeeter仮想I/O
- Discord、OBS、Chrome、FL Studio等のWindows DAW

## E. ドライバー段階

- Driver Verifier
- HLK Audio playlist
- render→captureのbit-exact PRBSテスト
- 8/16/44.1/48/96/192 kHz、16/24/32-bit、1/2/8ch
- ポート作成／削除1000回、再起動、アップグレード、アンインストール
- HFP/Phone Linkなど異なるcapture cadenceのクライアント
