# TheGreeneningOptimizer
The Greenening の動作を軽くするModです。  
画質設定を最低まで落としても 10〜30 FPS くらいしか出ない状態を改善し、  
プレイ中やアップグレード・ガーデン画面も含めて全体的に軽くします。  

ゲームの進行やセーブデータには影響ありません。  

# 導入方法
1. [releases](https://github.com/yu-ituki/Mod_TheGreenening/releases/tag/v1.0.0) から `TheGreeneningOptimizer_v1.0.0.zip` をダウンロードします。  
2. zip を展開し、ゲームを終了した状態で `Apply.bat` を実行してください。  
   初回実行時に元ファイルが `.orig` として自動でバックアップされます。  

# 設定ファイル
適用後、ゲームフォルダ直下に `optimizer.json` が作られます。  
基本的には初期設定のままで大丈夫です。  
見た目や挙動を変えたい場合はメモ帳などで編集して、ゲームを再起動してください。  

* `Enabled`：Mod全体のオン／オフ
* `DisableVolumetricFog` / `DisableSsao` / `DisableGlow` など：重い描画効果のオン／オフ
* `DisableBlurVignette` / `DisableGodRays` / `DisableCookieLight`：画面全体の演出やライトのオン／オフ
* `MaxShadowSize` / `MaxShadowFilter`：シャドウの解像度とフィルタ上限（`0` / `-1` でゲーム標準のまま）
* `FastGroundTextureUpdate` / `GroundTextureUpdateIntervalFrames`：地面フォグ更新の軽量化と更新間隔
* `FixSilhouetteSpam` / `ThrottleUiUpdates`：シルエット更新とHUD更新の間引き
* `UpgradeScreenUpdateIntervalFrames` / `GardenUiUpdateIntervalFrames`：アップグレード／ガーデン画面の更新間隔
* `MaxHitGroundEffectsPerFrame` / `MaxSmallResourceNumbersPerFrame`：1フレームあたりの着弾エフェクトと小数値の上限

# 元に戻す方法
* `Restore.bat` を実行するとバックアップから元の状態に戻ります。  
* もしくは Steam の「ゲームファイルの整合性を確認」でも元に戻せます。  

---

# 技術的な詳細
`Mono.Cecil` で `The Greenening.dll` に IL パッチを当て、  
ランタイム DLL（`TheGreenening.Optimizer.dll`）を呼ぶ形にしています。  
`The Greenening.deps.json` への登録もパッチャー側で自動で行います。  

## 描画まわり（GPU）

### 最低画質でも切れないポストプロセスを切る
各シーンの Environment リソースで SSAO や Volumetric Fog が有効になっています。  
ゲーム側の `ApplyQualityLevel` が、Godot 4 では実行中に反映されない  
`ProjectSettings.SetSetting` を呼んでいるため、最低画質にしても負荷が下がりません。  

そこでシーン読み込み時や画質変更後に、各シーンの Environment を直接書き換えて  
VolumetricFog・SSAO・SSIL・SDFGI・SSR を無効にしています。  

### 白飛び防止で Glow も切る
Volumetric Fog を切るとフォグによる暗さがなくなり、  
Glow（Bloom）が強く反応してドームの顔などが白飛びしてしまいます。  

そのため `GlowEnabled` も無効にしています。  
シーン切替時に非同期で再有効化される処理も抑えています。  

### フルスクリーン演出とシャドウの調整
画面全体のミップマップ生成が走る BlurVignette と、  
GodRays・CookieLight を無効にしています。  
シーン切替時に `ColorRect` が白画面にならないよう、透明化も行っています。  

あわせて TAA / MSAA を抑え、  
シャドウはモアレが出ない `2048` / `SoftLow` を上限にしています。  

## 処理まわり（CPU）

### 地面フォグの SetPixel を一括転送に変更
元処理では `FogState.CheckStateChanges` が変化ピクセル1個ごとに  
`renderImage.SetPixel` を呼んでおり、1フレームに数千〜数万回の呼び出しが発生していました。  

C# 側の `byte[]` バッファに RGBA8 をまとめて書き込み、  
更新タイミングで `Image.SetData` と `ImageTexture.Update` を  
1回だけ呼ぶ形に置き換えています（更新間隔も2フレームおきに間引き）。  

### シルエット更新の連打を抑制
水滴が1滴当たるたびに `DiscoManager.UpdateSilhouettes` が呼ばれ、  
未発見オブジェクト全件へ同じテクスチャを再設定していました。  

これを1フレーム最大1回までに制限しています。  

### UI・エフェクトの間引き
同じフレーム内で何度も呼ばれる `IngameUI.UpdateUI` をまとめて更新するようにしています。  
着弾パーティクルと小さい数値（Small のみ）についても、  
1フレームあたりの生成数に上限を入れています。  

### アップグレード／ガーデン画面の更新間引き
放置中でも毎フレーム全アップグレードの `UpdateState` や  
ガーデン UI の更新が走っていたため、数フレームおきに間引いています。  

購入時や画面を開いた直後はそのまま即時反映されます。  

### その他
* `FogState.GetUV` の毎滴 `AffineInverse()` 計算を、キャッシュ済みの `groundInverse` 参照に変更  
* `ObjectPool<T>.Return` の `Contains` + `Remove` を末尾スワップ削除に変更  
