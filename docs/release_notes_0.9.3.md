EraseStand 0.9.3 は最初の公開ベータです。 / First public beta.

**無保証（MIT ライセンス）。消去したデータは元に戻せません。必要なデータが入っていないことを確かめたディスクにだけ使ってください。**
**No warranty (MIT License). Erased data cannot be recovered. Use only on disks that hold nothing you need.**

## できること / Features

- 1 回上書き（疑似乱数／0x00）＋読み戻し検証（しない＝既定／約 10%／全域） / Single overwrite pass + optional read-back verification (none by default / ~10% / full)
- 最大 4 台の同時消去 / Up to 4 disks at a time
- ドライラン（書き込みなし）が既定で ON / Dry run (no writes) is ON by default
- 消去前後の SMART と SMART 画像、消去証明書（PNG・PDF） / SMART before and after, SMART report, certificate (PNG/PDF)
- 任意で DateSealed に記録の指紋を登録 / Optional DateSealed timestamp of the record fingerprint
- 日本語・英語 / Japanese and English
- USB のケース・お立ち台越しでもドライブ本来の型番・シリアル番号を読み、照合に使う（ATA IDENTIFY） / Reads the drive's own model and serial through USB enclosures and docks (ATA IDENTIFY) and uses them for identity checks

## 動作環境 / Requirements

Windows 10 22H2 / 11 (x64)、管理者権限 / administrator rights。.NET のインストールは不要 / no .NET installation needed.

## 注意 / Notes

- NIST SP 800-88 Rev.2 の Clear の方法に沿っていますが、第三者機関の認証は受けていません。 / Follows the Clear method of NIST SP 800-88 Rev.2; not certified by any third party.
- SSD の予備領域や HPA／DCO には上書きが届かないことがあります。 / Overwriting may not reach SSD spare areas or HPA/DCO.
- コード署名をしていないため、SmartScreen の警告が出ることがあります（「詳細情報」→「実行」）。 / Not code-signed; SmartScreen may warn ("More info" → "Run anyway").

## SHA-256

`EraseStand-0.9.3-win-x64.SHA256SUMS.txt` を参照してください。 / See the SHA256SUMS file.
| ファイル / File | SHA-256 | DateSealed |
|---|---|---|
| `EraseStand-0.9.3-win-x64.zip` | `ee5da3171695a82e0450ed868363f549f6775b17e0a60cc2f04b2dbf73e489b2` | https://datesealed.com/c/2b4a112d3b61d5e0 |
| `EraseStand.exe` | `6a23f8decf459cd0f50570fe073681a07bd6bb3ba1f8c948f3c78a2360c55391` | https://datesealed.com/c/261717a0e2283b81 |

DateSealed は、このハッシュがその日時に存在したことの時刻証明です。コード署名の代わりではありません。 / DateSealed proves these hashes existed at that time; it is not a code signature.
