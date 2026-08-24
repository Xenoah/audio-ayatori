# Audio Ayatori

[![CI](https://github.com/Xenoah/audio-ayatori/actions/workflows/ci.yml/badge.svg)](https://github.com/Xenoah/audio-ayatori/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Xenoah/audio-ayatori?include_prereleases)](https://github.com/Xenoah/audio-ayatori/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

Windows 10/11用のノード式オーディオ・パッチベイです。マイク、スピーカー、既存の仮想ケーブルを同じキャンバス上に置き、分岐、合成、経路ごとのゲイン／ミュートを構成します。

<!-- Screenshot: replace this comment with the final image URL when available. -->

> 公開済みの **v0.2.0-alpha.1 MVP** は既存のWindowsオーディオエンドポイントを使うルーターです。mainにはAudio Ayatori独自のACX仮想ケーブル、動的追加／削除、LocalSystem管理サービスの開発実装もありますが、Microsoft署名済みドライバーを同梱した完成版ではありません。

## ダウンロード

[GitHub Releases](https://github.com/Xenoah/audio-ayatori/releases) から `audio-ayatori-v0.2.0-alpha.1-win-x64.zip` を取得し、展開後に `AudioAyatori.exe` を実行してください。自己完結版のため.NETランタイムの別途導入は不要です。`symbols` ZIPはデバッグ用で、通常の利用には不要です。ダウンロード後は同じReleaseの `audio-ayatori-v0.2.0-alpha.1-SHA256SUMS.txt` でファイルを検証できます。

初回起動時にWindows SmartScreenが表示される場合があります。現時点のアプリ本体はコード署名されておらず、独自仮想ポート用ドライバーも含みません。

## 採用構成

- UI／制御: C# 14、.NET 10 LTS、WPF
- 音声I/O: WASAPI、NAudio 3.0.1
- グラフ: UI非依存の純粋C#コア
- 仮想ポート: C++20 + KMDF + ACX 1.1（開発実装、48 kHz／stereo固定）

.NET側は `IAudioClient3` の低遅延共有モード、イベント駆動、MMCSS `Pro Audio` を優先し、機器が対応しなければ標準共有モードへ戻します。ドライバー層とUI／音声グラフを分離しているため、計測結果に応じてユーザーモードエンジンだけをネイティブC++へ差し替えられます。

## MVP機能

- 有効な再生／録音デバイスの列挙
- マイク／録音デバイス、再生デバイスのループバックを入力ノード化
- スピーカー／既存仮想ケーブル入力を出力ノード化
- 1入力から複数出力への分岐
- 複数入力のミックス
- 経路ゲインとミュート
- 循環接続や不正方向接続の拒否
- プロファイルのJSON保存／読込
- 実際に低遅延モードが有効になったかを診断表示
- VB-CABLE／VoiceMeeter等の既存仮想端点を識別し、選択できる用途と適合するノード種別を表示
- リアルタイムミキサーの開始順序と連続供給を修正し、仮想端点で無音または再生停止になり得る問題を改善
- 1／2ch録音端点はネイティブmix formatで開き、5.1／7.1等の多ch端点はWindows共有モードで内部形式へ変換。端点ごとの低遅延fallback理由も診断表示
- Capture／Loopback／Mixer／Renderを形状と記号で識別できるノード表示
- ルーティング実行中、ミュートされていない接続上に方向を示す発光ドットを表示
- 循環接続候補とループ箇所を警告表示し、循環を含むグラフの開始を拒否
- 選択中のノード／接続を `Delete` または `Backspace` で削除

## 使い方

1. 左の一覧でデバイスを選び、表示された利用可能な用途から録音入力・再生音ループバック・出力のいずれかとしてキャンバスへ追加します。
2. 必要ならMixerを追加します。
3. ノード右側の丸をクリックし、接続先ノード左側の丸をクリックします。同じ出力から複数回つなぐと分岐します。
4. 接続線をクリックすると、右側でゲインとミュートを編集できます。選択中のノードまたは接続は `Delete`／`Backspace` でも削除できます。
5. 循環候補には警告が表示されます。循環を解消してから「ルーティング開始」で音声経路を確定します。実行中に編集した場合は停止・再開始で反映します。

既存のVB-CABLEを使う場合は、`CABLE Output`を録音入力、`CABLE Input`を出力として追加します。Audio AyatoriはVB-CABLEを同梱・改変しません。

## Windowsでのビルド

前提:

- Windows 10 2004以降、推奨はWindows 11
- .NETデスクトップ開発ワークロードを導入したVisual Studio
- .NET 10 SDK
- PowerShell 7（`scripts/publish.ps1` の実行に使用）

```powershell
dotnet restore .\AudioAyatori.sln
dotnet test .\AudioAyatori.sln -c Release
dotnet run --project .\src\AudioAyatori.App\AudioAyatori.App.csproj -c Release
```

自己完結版を作る場合:

```powershell
.\scripts\publish.ps1 -Runtime win-x64
```

このpublish出力には管理サービスが `artifacts\win-x64\Service` として含まれます。
テスト署名ドライバーを先に導入した開発機で、管理者PowerShellから次を実行します。

```powershell
.\artifacts\win-x64\Service\Install-Service.ps1
```

インストーラーはサービス一式をACL保護された `%ProgramFiles%\Audio Ayatori\Service`
へコピーし、LocalSystem／自動起動で登録します。希望する仮想ケーブルは
SYSTEM／Administratorsだけが変更できる
`%ProgramData%\AudioAyatori\virtual-cables.json` へ永続化されます。
ドライバーの開発用署名・導入手順は [driver/README.md](driver/README.md) を参照してください。

隔離したWindowsテスト機では、サービス導入後に完全な実機ゲートを実行できます。

```powershell
.\driver\tests\Invoke-DriverE2E.ps1 -StressIterations 100
```

このゲートはbit-exact PRBS、使用中削除拒否、動的端点の消滅、100回の
CREATE／LIST／REMOVE、サービス永続化、非管理者pipe／管理者専用IOCTL境界を検証します。

## 重要な制約

- 「ラグなし（0 ms）」は不可能です。アプリ、Windows Audio Engine、ドライバー、USB／Bluetooth機器にそれぞれバッファがあります。
- 低遅延対応機器での第一受入目標は、Audio Ayatori内部の付加遅延を1 quantum以下、実測往復を概ね10～15 ms級に置きます。一般的な共有モード機器ではそれ以上になります。
- Bluetooth HFP/A2DPはコーデックと無線バッファが支配的なので、Audio Ayatoriだけでは低遅延化できません。
- 複数の物理デバイスには独立クロックがあります。MVPはリサンプルとバッファで吸収しますが、長時間のサンプル精度同期は将来の適応リサンプラー対象です。
- 仮想ポートをWindowsへ新規公開するにはカーネルドライバーとMicrosoft署名が必要です。純粋なC#アプリだけでは作れません。
- v0.2.0-alpha.1ではデバイス抜去後の自動グラフ再構築、独立クロック間の適応SRC、8chチャンネルマトリクスは未実装です。まずWindows実機でMVPを計測し、その結果をネイティブC++エンジンとACXドライバーへ反映します。

調査根拠は [docs/VBCABLE_RESEARCH.md](docs/VBCABLE_RESEARCH.md)、設計判断は [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)、Windows実機検証は [docs/WINDOWS_TEST_PLAN.md](docs/WINDOWS_TEST_PLAN.md) を参照してください。
