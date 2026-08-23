# Audio Ayatori

[![CI](https://github.com/Xenoah/audio-ayatori/actions/workflows/ci.yml/badge.svg)](https://github.com/Xenoah/audio-ayatori/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Xenoah/audio-ayatori?include_prereleases)](https://github.com/Xenoah/audio-ayatori/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

Windows 10/11用のノード式オーディオ・パッチベイです。マイク、スピーカー、既存の仮想ケーブルを同じキャンバス上に置き、分岐、合成、経路ごとのゲイン／ミュートを構成します。

![Uploading image.png…]()


> 現在は **v0.1.0-alpha.1 MVP** です。既存のWindowsオーディオエンドポイントを使うルーターは実装済み、Audio Ayatori独自の仮想エンドポイントを追加するACXドライバーは設計・制御契約までです。署名済みドライバーを同梱した完成版ではありません。

## ダウンロード

[GitHub Releases](https://github.com/Xenoah/audio-ayatori/releases) から `win-x64` のZIPを取得し、展開後に `AudioAyatori.exe` を実行してください。自己完結版のため.NETランタイムの別途導入は不要です。

初回起動時にWindows SmartScreenが表示される場合があります。現時点のアプリ本体はコード署名されておらず、独自仮想ポート用ドライバーも含みません。

## 採用構成

- UI／制御: C# 14、.NET 10 LTS、WPF
- 音声I/O: WASAPI、NAudio 3.0.1
- グラフ: UI非依存の純粋C#コア
- 仮想ポート: C++20 + KMDF + ACX 1.1（次段階）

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

## 使い方

1. 左の一覧でデバイスを選び、録音入力・再生音ループバック・出力のいずれかとしてキャンバスへ追加します。
2. 必要ならMixerを追加します。
3. ノード右側の丸をクリックし、接続先ノード左側の丸をクリックします。同じ出力から複数回つなぐと分岐します。
4. 接続線をクリックすると、右側でゲインとミュートを編集できます。
5. 「ルーティング開始」で音声経路を確定します。実行中に編集した場合は停止・再開始で反映します。

既存のVB-CABLEを使う場合は、`CABLE Output`を録音入力、`CABLE Input`を出力として追加します。Audio AyatoriはVB-CABLEを同梱・改変しません。

## Windowsでのビルド

前提:

- Windows 10 2004以降、推奨はWindows 11
- .NETデスクトップ開発ワークロードを導入したVisual Studio
- .NET 10 SDK

```powershell
dotnet restore .\AudioAyatori.sln
dotnet test .\AudioAyatori.sln -c Release
dotnet run --project .\src\AudioAyatori.App\AudioAyatori.App.csproj -c Release
```

自己完結版を作る場合:

```powershell
.\scripts\publish.ps1 -Runtime win-x64
```

## 重要な制約

- 「ラグなし（0 ms）」は不可能です。アプリ、Windows Audio Engine、ドライバー、USB／Bluetooth機器にそれぞれバッファがあります。
- 低遅延対応機器での第一受入目標は、Audio Ayatori内部の付加遅延を1 quantum以下、実測往復を概ね10～15 ms級に置きます。一般的な共有モード機器ではそれ以上になります。
- Bluetooth HFP/A2DPはコーデックと無線バッファが支配的なので、Audio Ayatoriだけでは低遅延化できません。
- 複数の物理デバイスには独立クロックがあります。MVPはリサンプルとバッファで吸収しますが、長時間のサンプル精度同期は将来の適応リサンプラー対象です。
- 仮想ポートをWindowsへ新規公開するにはカーネルドライバーとMicrosoft署名が必要です。純粋なC#アプリだけでは作れません。
- v0.1.0-alpha.1ではデバイス抜去後の自動グラフ再構築、独立クロック間の適応SRC、8chチャンネルマトリクスは未実装です。まずWindows実機でMVPを計測し、その結果をネイティブC++エンジンとACXドライバーへ反映します。

調査根拠は [docs/VBCABLE_RESEARCH.md](docs/VBCABLE_RESEARCH.md)、設計判断は [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)、Windows実機検証は [docs/WINDOWS_TEST_PLAN.md](docs/WINDOWS_TEST_PLAN.md) を参照してください。
