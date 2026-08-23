# アーキテクチャ

## 結論

Audio Ayatoriを次の3境界に分けます。

1. `AudioAyatori.Core`: 保存可能なノードグラフ、検証、経路コンパイル。OS／UI非依存。
2. `AudioAyatori.Audio.Windows`: WASAPIエンドポイント列挙と実行時ルーティング。UI非依存。
3. `AudioAyatori.App`: WPFのノードUI、プロファイル、診断。

独自仮想ポートは第4境界として、C++20/KMDF/ACX 1.1ドライバーと最小権限サービスへ分離します。

```mermaid
flowchart TB
  UI["WPF ノードUI"] --> Core["Core グラフ"]
  Core --> Engine["WASAPI 実行エンジン"]
  Engine --> Endpoints["既存エンドポイント"]
  UI --> Service["管理サービス"]
  Service --> Driver["ACX 仮想ポート"]
  Driver --> Endpoints
```

## なぜC#/.NET 10 LTSか

UI、プロファイル、デバイス変化、診断の改修速度を優先します。NAudio 3.0.1は.NET 9以上を要求し、`WasapiPlayer`／`WasapiRecorder`で`IAudioClient3`低遅延共有モード、イベント駆動、MMCSS、zero-copy callback、デバイス変化通知を公開しています。2026年時点の土台はサポート期間が長い.NET 10 LTSとします。音声エンジンは独立プロジェクトに隔離するため、実測でGCや抽象化コストが問題になった場合だけC++へ置換できます。

リアルタイム経路では以下を守ります。

- コールバック内でログ、UI更新、ファイルI/Oを行わない。
- グラフ変更は実行中のオブジェクトを直接組み替えず、新グラフを構築して境界で切り替える。
- ルートごとに事前生成したバッファを使う。
- ミックスは32-bit float。出力前にクリップを監視する。
- 可能なら全ノードを同一サンプルレートに合わせ、不要なSRCを避ける。
- 例外時は音声スレッドを巻き込まず、経路停止と診断通知へ変換する。

## ノード意味論

| ノード | 入力 | 出力 | 実体 |
|---|---:|---:|---|
| Capture | 0 | 1 | マイク、録音エンドポイント |
| Loopback | 0 | 1 | 再生エンドポイントのWASAPI loopback |
| Mixer | N | 1 | 32-bit float加算 |
| Render | 1 | 0 | スピーカー、ヘッドホン、仮想ケーブル入力 |

グラフはDAGです。分岐は1つの出力から複数接続、合成は複数経路がMixerまたは同じRenderへ到達することで表します。コンパイラーは各Source→Render経路を平坦化し、経路ゲインをdB加算、ミュートを論理和で伝播します。

## 仮想ポート

新規開発ではMicrosoftが推奨するACX 1.1を採用します。ACXはWindows 10 2004以降で利用でき、Circuitを実行時に生成できます。これを「仮想ポート追加」の基礎にします。

1本の仮想ケーブルは、再生Circuit、録音Circuit、共有SPSCリング、独立QPC駆動位置カウンターを持ちます。ユーザーモードのノードグラフはドライバー内部へ入れず、ドライバーはエンドポイント公開と低レベル搬送だけに限定します。

MicrosoftのSysVADは有用な参照ですが、そのままでは実ミキシングせず、capture/loopbackをトーン生成で模擬します。Audio Ayatoriのケーブル実装はACX AudioCodec sampleを出発点に、render→ring→captureを実装する必要があります。

## 署名・配布

開発中は専用テストPCでtest-signingを使います。本番配布はEV証明書、Hardware Developer Program、HLK試験、Hardware Dashboard署名を標準経路にします。現在のattestation signingはテスト用途に限定し、一般配布の前提にはしません。Secure Bootを無効化させる配布は行いません。

## 公式根拠

- [Microsoft: Low Latency Audio](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/low-latency-audio)
- [Microsoft: ACX version information](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/acx-version-overview)
- [Microsoft: ACX overview](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/acx-audio-class-extensions-overview)
- [Microsoft: ACX streaming](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/acx-streaming)
- [Microsoft: SysVAD sample](https://learn.microsoft.com/en-us/samples/microsoft/windows-driver-samples/sysvad-virtual-audio-device-driver-sample/)
- [Microsoft: Driver signing requirements](https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/code-signing-reqs)
- [NAudio 3.0.1 release](https://github.com/naudio/NAudio/releases/tag/v3.0.1)
- [Microsoft: .NET support policy](https://dotnet.microsoft.com/en-us/platform/support/policy)
