# Mod_TheGreenening
The Greenening のMod群です。  
神ゲーなのでみんな布教用に100本くらい買ってください。  

ゲームリンク  
https://store.steampowered.com/app/3441280  

# 公開中のMod
## TheGreeneningOptimizer
異常に重い（設定を下げても 10〜30 FPS くらいしか出ない）のを軽くするModです。  
詳細は[こちら](./Optimizer/README.md)に書いてます。  

# 導入方法
[releases](https://github.com/yu-ituki/Mod_TheGreenening/releases) から zip をダウンロードして適当なフォルダに展開し、  
ゲームを終了した状態で `Apply.bat` を実行してください。  
自動で見つからない場合はゲームフォルダを `Apply.bat` にドラッグ＆ドロップしてください。  
（パッチャーの exe はたまにウイルスチェッカーに引っかかるっぽいので、何かあったら気にせず除外設定してください）  

基本的にはそれだけで動作します。  
元に戻したいときは `Restore.bat` を実行するか、  
Steam の「ゲームファイルの整合性を確認」を使ってください。  

# 各Modのビルド手順
## 開発環境
* Windows 10/11
* .NET 7 SDK

## ビルド手順
1. `build.bat` にゲームの `data_The Greenening_windows_x86_64` フォルダのパスを渡して実行してください。  
2. `release` フォルダに一式が出力されるので、`Apply.bat` を実行すれば動きます。  

# その他
その他不明点があれば[こちら](https://x.com/ituki_yu)に質問してきてください。  
あと良さげなModが出来たら自分も使いたいのでください。  

# ライセンスと免責
MITライセンスです。  
あと何も責任は取りません。  
