# VB-CABLE仕様調査（2026-08-22確認）

## 仕様要約

| 項目 | 公式仕様 |
|---|---|
| 本質 | ハードウェアを持たないWindowsオーディオドライバー。再生側の `CABLE Input` へ送った音を録音側の `CABLE Output` へ転送 |
| 対応OS | XP SP2～Windows 11、32/64 bit。現行Win10/11版はARM64対応 |
| API | MME / WASAPI / KS / DirectX。標準VB-CABLE自体にはASIOエンドポイントなし |
| 現行Win10/11再生端子 | Speaker型は最大8ch、Line Out型は最大16ch。2つの再生入力は同時使用不可 |
| 既定形式 | Win10/11は48 kHz・ステレオ。旧版は44.1 kHz・ステレオ |
| I/O | 現行Win10/11は8～192 kHz、16/24 bit。通常1～8ch、Line側は最大16ch |
| 内部SR | 44.1 / 48 / 88.2 / 96 / 176.4 / 192 kHz。入力と出力が異なる場合は内部SRC |
| 複数ケーブル | 基本CABLEにA/B、C/Dを加え、公式製品では合計最大5本。実行時に任意本数を生成する方式ではない |
| ループバック | 現行版はWASAPI loopbackをドライバー側で実装し、既定で有効 |
| ルーティング | ケーブル1本は原則1対1。任意分岐、ノードグラフ、ユーザーミキサーは別アプリが必要 |

現行Reference Manual revision 3は2024年10月版で、掲載ドライバーバージョンは3.3.1.7です。

## 遅延

VB-CABLE自身もゼロ遅延ではありません。公式説明では連続ストリームに入力・内部・出力の3バッファを必要とし、概算は次式です。

```text
Max Latency = 3 × 最大クライアントバッファ × InternalSR / I/O SR
```

既定のパイプ値は7168 samplesです。48 kHzで約149 ms相当の容量ですが、これは実測E2E遅延そのものではありません。最大512 samplesの利用条件なら1536 samples（48 kHzで約32 ms）が公式例です。小さくしすぎると音切れまたは無音になり、MME、KS、WASAPIや各アプリのバッファ差により最適値も変わります。

## ライセンス上の扱い

- 基本VB-CABLEはDonationware。業務・法人利用は有償ライセンスが必要です。
- A+BとC+DはWebshopから取得する別製品です。
- 基本版の再配布について公式ライセンスページとPack内readmeの表現に差があるため、製品へ同梱する場合はVB-Audioの書面確認またはDistributor License取得を前提にします。
- A+B/C+Dの同梱・再配布、ドライバー改変、再ブランド化は行いません。

Audio AyatoriはVB-CABLEのバイナリやコードを組み込まず、インストール済みであれば通常のWindowsエンドポイントとして利用する方針です。

## 一次情報

- [VB-CABLE製品ページ](https://vb-audio.com/Cable/)
- [VB-CABLE Reference Manual revision 3](https://vb-audio.com/Cable/VBCABLE_ReferenceManual.pdf)
- [VB-Audioライセンス](https://vb-audio.com/Services/licensing.htm)
- [VB-Audio General Terms](https://shop.vb-audio.com/en/content/3-Terms-of-use)
