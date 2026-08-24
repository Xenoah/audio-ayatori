# Audio Ayatori Virtual Port Driver lane

このディレクトリは独自仮想ポートの設計境界です。`Acx/`には、
Microsoft AudioCodec sampleを出発点とするKMDF/ACXドライバーがあります。
一般配布用に署名されたカーネルバイナリはまだ含みません。

## 採用

- C++20
- KMDF
- ACX 1.1
- 対象: Windows 10 2004以降、x64/ARM64
- 参照: Microsoft `audio/Acx/Samples/AudioCodec`

## 1ケーブルの構成

- `Audio Ayatori Input N`: render endpoint
- `Audio Ayatori Output N`: capture endpoint
- interleaved PCM/float用の境界固定SPSCリング
- QPC基準の独立したdevice position
- underrun時はsilence、overrun時は古いデータを破棄して連続性を維持
- 既定48 kHz / stereo。最初は48 kHz float/PCMへ絞り、HLK後に形式を拡張

ドライバーにはノードグラフ、SRC、UI、プロファイルを持たせません。障害範囲を小さく保つためです。

## 制御面

非管理者UIはローカルの管理サービスへ名前付きパイプで要求します。サービスが要求を検証し、管理者専用デバイスインターフェースへIOCTLを送ります。ドライバーは最大8本のRaw child PDOを列挙し、各子PDOへrender／capture Circuitを一組ずつ公開します。要求形式は `port-control.schema.json` を参照してください。

ネイティブABI v1の最小操作は次のとおりです。

- `IOCTL_AYATORI_CREATE_CABLE`: 呼び出し側GUIDと1〜64文字の表示名で子PDOを追加
- `IOCTL_AYATORI_LIST_CABLES`: GUID、状態、使用中stream数、表示名を一覧取得
- `IOCTL_AYATORI_REMOVE_CABLE`: 子PDO単位で非同期削除。render／captureのどちらかにstreamが存在すれば`STATUS_DEVICE_BUSY`

最初の搬送形式は48 kHz、stereo、32-bit IEEE float固定です。
SPSCリングの契約に合わせ、ACX host pinとドライバー状態機械の両方で
render 1 stream／capture 1 streamに制限します。

## 参照サンプル取得

Windows上で次を実行するとMicrosoft公式ACX AudioCodec sampleだけを作業用に展開できます。

```powershell
.\Get-AcxReference.ps1 -Revision <reviewed-40-character-commit-SHA>
```

このスクリプトはAudio Ayatoriドライバーを生成しません。参照コードを取得するだけです。再現性を保つため、`-Revision`にはレビュー済みの40文字コミットSHAが必須です。

## ドライバーのビルド

Visual Studio 2022、Windows Driver Kit、ACX 1.1ヘッダー／ライブラリを導入した
Developer PowerShellで実行します。

```powershell
msbuild .\driver\Acx\AudioAyatori\AudioAyatori.Driver.sln `
  /restore /m /p:Configuration=Debug /p:Platform=x64
```

CREATE後に `Audio Ayatori Input 1`（render）と
`Audio Ayatori Output 1`（capture）がケーブルごとに現れます。開発中の導入方法は
`driver/tests` 配下のスクリプトを参照してください。ドライバー導入直後は管理用FDOだけで、音声端点は0本です。

テスト署名ドライバーとLocalSystem管理サービスを導入した隔離Windows機では、
次の一括ゲートが動的端点、実音声、削除、永続化、権限境界を検証します。

```powershell
.\driver\tests\Invoke-DriverE2E.ps1 -StressIterations 100
```

最初の搬送形式は48 kHz、stereo、32-bit IEEE float固定です。render packetは
ケーブル単位のNonPagedリングへ書き込まれ、capture packetが同じリングから
読み出します。underrunは無音補完、overrunは最古データを破棄します。

親の `ROOT\AudioAyatori` は制御用FDOだけを保持します。音声端点は
`AudioAyatori\Cable` に一致するRaw child PDOへ置かれ、子PDOの
PrepareHardwareでrender／captureの両Circuitを公開します。これにより、次段の
制御IOCTLから `AcxDeviceAddCircuitDevice`／`AcxDeviceRemoveCircuitDevice` を使って
ケーブル単位で列挙できます。

## 完成条件

- renderで書いたPRBSがcaptureから欠落なく取得できる
- position/cadenceがクライアントのpull周期ではなくQPCと宣言サンプルレートに従う
- 動的Circuit追加／削除
- Driver Verifier、HLK、x64/ARM64
- EV証明書とMicrosoft署名
