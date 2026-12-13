# EraseStand 開発メモ

## ビルド

.NET 10 SDK が必要です。

| 目的 | コマンド | 開発用ガード |
|---|---|---|
| 公開版の確認 | `dotnet build src/EraseStand -c Release` | なし |
| 開発・試験 | `dotnet build src/EraseStand -c Debug` または `-c Release -p:DevGuard=true` | あり |
| 配布 zip | `.\build_release.ps1`（`dotnet publish -c Release -p:Portable=true`） | なし |

起動時に管理者権限を求めます（`app.manifest` の `requireAdministrator`）。

## 開発用ガード（DEV_GUARD）

- `DEV_GUARD` を定義したビルド（Debug、または `-p:DevGuard=true`）だけ、`settings.json` の `devWriteAllowSerials` に入っているシリアル番号のディスクにしか書き込めません。初期状態は空なので、書き込みは一切できません。画面の下に「開発用ガード」の表示が出ます。
- 公開版（Release）にはガードが入りません。画面の下には版と配布ページが出ます。
- 試験で書き込みを許すディスクは、**明示的に指定された空の USB メモリか不要ディスクだけ**を登録します。

```json
{
  "devWriteAllowSerials": [ "テスト用USBメモリのシリアル番号" ]
}
```

## 安全の仕組み

- **一覧から除外**：システム／ブートディスク、Windows・ページファイル・このアプリ・ログのあるディスク、iSCSI／仮想／記憶域スペース／RAID などの対象外の接続方式、シリアル番号が取れないディスク、シリアル番号が重複しているディスク。
- **保護登録**：シリアル番号で登録したディスクは選べず、SMART の確認もしません（`settings.json` の `protectedDisks`）。
- **NAS の署名**：Linux RAID／LVM のパーティションがあると、確認画面でチェックを求めます。
- **確認画面**：選んだディスクを全部並べ、「消去」または「erase」を手で入力（貼り付け・ドラッグ不可）。
- **同時実行**：最大 4 台。ディスクごとに別スレッド・別ログ・別シード。同じシリアルへの二重実行は画面とエンジンの両方で止めます。
- **書き込み直前の照合**：一覧を取り直し、開いたハンドルでシリアル番号・製品 ID・容量・番号を照合。ボリュームのロック後にもう一度照合。
- **ドライラン**：既定で ON。照合までを本番と同じ手順で行い、読み取りだけ。

## SMART

`Core/Smart.cs`。送るのは読み取りのコマンドだけ（SMART READ DATA／READ THRESHOLDS／IDENTIFY DEVICE、NVMe の Get Log Page 02h）。

| 接続 | 方法 |
|---|---|
| SATA 直結 | `SMART_RCV_DRIVE_DATA` → だめなら SAT の ATA PASS-THROUGH(16) |
| USB | SAT の ATA PASS-THROUGH(16)（ブリッジが塞ぐことがある） |
| NVMe 直結 | `IOCTL_STORAGE_QUERY_PROPERTY`（StorageDeviceProtocolSpecificProperty → Adapter） |
| USB-NVMe | 未対応（取得不可と表示） |

消去の前（照合の後・ロックの前）と後（検証の後）に取得してログ（`smart` イベント）に残します。一覧を出すときには読みません（つないだだけのディスクに触らないため）。

## 証明書・SMART 画像

- `Reports/ReportRender.cs`：WPF で描いて PNG（1080px と 2 倍）。QR は QRCoder の行列から描く。
- `Reports/PdfImage.cs`：画像 1 枚の A4 PDF（外部ライブラリなし、リンク注釈付き）。
- `Reports/ReportData.cs`：公開用記録（決まった順番の JSON）と SHA-256。識別番号は言語によらず `hidden` にする。
- `Reports/DateSealedClient.cs`：`POST https://datesealed.com/api/v1/proofs`（`{"sha256": "..."}`）。利用者が確認したときだけ。
- 出力先：exe と同じフォルダの `output\{証明書番号}\`。

## 画像の確認（管理者権限不要）

`src/Probe`（作者の手元の確認用。配布物にもリポジトリにも入れない）で合成データから証明書・SMART 画像・PDF を出せます。ディスクには触りません。

```
dotnet build src/Probe -c Release
src\Probe\bin\Release\net10.0-windows\win-x64\Probe.exe result.txt render-sample
src\Probe\bin\Release\net10.0-windows\win-x64\Probe.exe result.txt identify-selftest
```

`identify-selftest` は、合成した IDENTIFY の解釈（型番・シリアル・容量・回転数・チェックサム・4Kn）と、シリアル重複の除外ルールを確かめます（20 項目、ディスクには触らない）。

## USB ブリッジ越しの識別（0.9.1）

- USB 接続のディスクは、一覧を作るときに SAT の ATA PASS-THROUGH(16) で IDENTIFY DEVICE（ECh、読み取りのみ）を送る。容量が記述子の容量と一致し、型番・シリアルが妥当（印字可能・4 文字以上・埋め草でない・チェックサム一致）なときだけ、ドライブ本来の型番・シリアルを使う（`IdentitySource.Ata`）。ブリッジの値は `Bridge*` に残す。
- 書き込みの直前（ハンドルを開いた直後と、ボリュームをロックした後）に、記述子の値（ブリッジ）と IDENTIFY の値の両方を照合する。IDENTIFY が失敗したら中止。
- シリアル重複の除外は `DuplicateSerialDisks`：使うシリアルが重複したら除外。記述子のシリアルが重複していても、IDENTIFY が取れたディスクは選べる。
- 保護登録は、本来のシリアルとブリッジのシリアルの両方で照合する（0.9.0 で登録したものも効く）。
- SATA 直結は記述子の値のまま。HDD／SSD が判定できないときだけ IDENTIFY の回転数（word 217）で決める。システム・ブートのディスクには送らない。

## ファイル

- `Core/DiskEnumerator.cs`：一覧と除外の判定
- `Core/EraseEngine.cs`：上書き・検証・照合・ロック・進捗・SMART の前後取得
- `Core/Smart.cs`：SMART の読み取り
- `Core/Pattern.cs`：シード付き乱数（xoshiro256**）
- `Core/EraseLog.cs`：ログ（テキスト＋JSON Lines、SHA-256）
- `Core/AppSettings.cs`：settings.json、操作ログ、版と配布ページの URL
- `Reports/*`：証明書・SMART 画像・PDF・DateSealed
- `CertificateWindow.xaml`：証明書の画面
- `Resources/Strings.resx`（英語）／`Strings.ja.resx`（日本語）：画面・証明書の文言
