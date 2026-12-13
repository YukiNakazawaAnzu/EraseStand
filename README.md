# EraseStand（イレーススタンド）

HDD・SSD・USB メモリを上書きで消去し、必要なら読み戻して検証する Windows 用のフリーソフトです。最大 4 台を同時に消去でき、消去前後の SMART と消去証明書（PNG・PDF）を出力できます。

Free Windows tool that overwrites HDDs, SSDs and USB drives and verifies them by full read-back. Up to 4 disks at a time, with before/after SMART reports and erasure certificates (PNG/PDF). [English README](docs/README_en.txt)

> **0.9.3 は公開ベータです。** 無保証（MIT ライセンス）。消去したデータは元に戻せません。消去は NIST SP 800-88 Rev.2 の Clear の方法に沿って行いますが、第三者機関の認証は受けていません。

## ダウンロード

- [Releases](https://github.com/YukiNakazawaAnzu/EraseStand/releases) から `EraseStand-0.9.3-win-x64.zip` を入手し、展開して `EraseStand.exe` を実行します。
- 配布ページ：<https://nkzw.jp/erasestand/>
- コード署名をしていないため、SmartScreen の警告が出ることがあります。zip の SHA-256 は Releases に載せています。

## 主な機能

- 1 回上書き（疑似乱数／0x00）＋読み戻し検証（しない＝既定／約 10% の抜き取り／全域）
- 最大 4 台の同時消去、ディスクごとの進捗・残り時間・中止
- ドライラン（書き込みなし）が既定で ON
- 誤消去の防止：システムディスク・iSCSI・仮想ディスク等の除外、保護登録、NAS の署名の確認、「消去」の手入力、書き込み直前のシリアル番号・容量の照合、ボリュームのロック
- SMART（SATA 直結・NVMe 直結・SAT 対応の USB）を消去前後に取得し、画像で出力
- 消去証明書（公開用は識別番号を伏せる／控え用は全桁）、公開用記録（JSON）と SHA-256
- 任意で [DateSealed](https://datesealed.com/) に記録の指紋（SHA-256 だけ）を登録
- 通信は DateSealed への登録を選んだときだけ。レジストリ・AppData には書き込まない（ポータブル）
- 日本語・英語

詳しくは [README_ja.txt](docs/README_ja.txt) をご覧ください。

## 動作環境

Windows 10 22H2 / Windows 11（x64）、管理者権限。.NET のインストールは不要です（.NET 10 を同梱）。

## ビルド

.NET 10 SDK が必要です。

```
dotnet build src/EraseStand -c Release
```

配布用の zip は `build_release.ps1` で作ります（`dist\` に zip と SHA256SUMS を出力）。開発用のビルドについては [src/README_開発.md](src/README_開発.md) を参照してください。

## ライセンス

[MIT License](LICENSE) © 2026 Yuki Nakazawa。同梱している他のソフトウェアのライセンスは、配布 zip の `THIRD-PARTY-NOTICES.txt` にあります（QRCoder：MIT、.NET ランタイム：MIT）。

## 問い合わせ

[Issues](https://github.com/YukiNakazawaAnzu/EraseStand/issues) または <https://nkzw.jp/> のお問い合わせからお願いします。
