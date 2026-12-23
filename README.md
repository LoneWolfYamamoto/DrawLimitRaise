# Guiding Lands Draw Limit Raise (DrawLimitRaise) 1.0.1

Raises the limit of the game's draw list from 10000 to 20000 entries at game start. It is a fix for the crash that can happen in the Guiding Lands on heavily modded games when the draw list overflows.

## What it does

- Every frame the game builds a list of the things to draw. This list has a fixed limit of 10000 entries, and the game crashes when more are needed. On heavily modded games this can happen in the Guiding Lands.
- At game start the plugin raises this limit to `Entries` (default `20000`). Only values in memory are changed; the game's exe file is not changed.

## Requirements

- Monster Hunter: World: Iceborne (PC / Steam), game version 15.23 (build 421810).
- SharpPluginLoader 2.0.0 (https://github.com/Fexty12573/SharpPluginLoader) and the .NET 8 runtime. With another version of SharpPluginLoader some features may switch themselves off.

## Installation

1. Install SharpPluginLoader 2.0.0 first.
2. Extract the zip into the game folder (the folder that contains `MonsterHunterWorld.exe`), so that `nativePC\plugins\CSharp\DrawLimitRaise\DrawLimitRaise.dll` exists.
3. The config file `nativePC\plugins\CSharp\DrawLimitRaise\DrawLimitRaise.json` is created on the first start. Edit it while the game is closed.

## Usage

- No key is needed. It works as soon as it is installed.
- The limit is changed only once, at game start, so a change to the settings takes effect at the next game start. To switch the plugin off, set `Enabled` to `false` and restart the game.
- `F5` opens the settings menu: shows in game whether the limit was raised at this game start, and to how many entries. The limit is changed only once at game start, so the menu cannot switch it.

## Settings

| Setting | Default | Description |
|---|---|---|
| `Name` | `"DrawLimitRaise"` | Config name used by SharpPluginLoader. Do not change. |
| `Version` | `"1"` | SharpPluginLoader's config-format field, not the mod version. Leave it as it is. |
| `Enabled` | `true` | `false` changes nothing. |
| `Entries` | `20000` | Limit of the draw list. `10000` to `30000`, rounded to a multiple of 1000 (for example `15500` becomes `16000`); a value outside the range is set to the nearest end. `10000` is the game's own value and changes nothing. Memory use grows by about 1 MB at `20000` and about 2 MB at `30000`. |
| `WriteLog` | `false` | `true` writes a detailed log to `nativePC\plugins\CSharp\DrawLimitRaise\logs\` (a new file at each game start). |

## Settings menu (F5)

- Press `F5` in the game to open the settings menu. It is built into this mod, so there is nothing else to download.
- The menu lists all SharpPluginLoader mods you have installed. Most mods by LoneWolfYamamoto can be switched on and off and set up there while you play.
- With several of these mods installed, there is still only one menu.
- The menu starts in English and can be switched to Japanese. The language also applies to the settings screens of the mods. Its key (`MenuKey`), its language and the values you change are kept in `nativePC\plugins\CSharp\ModMenuSettings\ModMenuSettings.json`. Mods with a settings screen of their own keep their settings in their own json file.
- A value you changed in the menu is used again at the next start, even if you edit the mod's config file. To change it, use the menu again, or delete `ModMenuSettings.json` while the game is closed.

## Multiplayer

No effect on other players and no gameplay advantage. It only enlarges a list used to draw your own screen. It sends nothing over the network and does not touch save data.

## Known issues

- If the game needs more entries than `Entries` (more than 20000 with the default), it crashes as before.
- The larger list takes its memory at game start. If that memory cannot be given, the game may crash right after start. In that case remove the plugin or lower `Entries`.
- If another mod has changed the same part of the game's code, this plugin changes nothing (the reason is written to the SharpPluginLoader log).
- If the config file cannot be read (for example because of a typing error), the plugin changes nothing in that session.

## Uninstallation

Close the game and delete the folder `nativePC\plugins\CSharp\DrawLimitRaise`. When you have removed all mods by LoneWolfYamamoto, you can delete the folder `ModMenuSettings` too.

## Disclaimer

- This is an unofficial mod. It is not affiliated with Capcom or Nexus Mods. Monster Hunter is a trademark of Capcom Co., Ltd.
- The mod reads and writes values in the game's memory while the game runs. Back up your save data and use it at your own risk.
- The software is provided "as is", without warranty of any kind (see `LICENSE`). The author is not responsible for any damage resulting from its use.

## Credits

- SharpPluginLoader by Fexty (MIT License): https://github.com/Fexty12573/SharpPluginLoader

## Building from source

1. Install the .NET 8 SDK.
2. Copy `SharpPluginLoader.Core.dll` from `<game>\nativePC\plugins\CSharp\Loader\` into a folder named `ref` next to `DrawLimitRaise.csproj` (or pass the folder with `-p:SplRefDir=<folder>/`).
3. Run `dotnet build -c Release`. The plugin is written to `bin\Release\net8.0\DrawLimitRaise.dll`.

## License

MIT License, Copyright (c) 2026 LoneWolfYamamoto. See `LICENSE` (`LICENSE.txt` in the zip).

Source: https://github.com/LoneWolfYamamoto/DrawLimitRaise

## 日本語

**描画リストの上限引き上げ（導きの地のクラッシュ対策）**

起動時に、ゲームの描画リストの上限を 10000 から 20000 に引き上げます。MOD を多く入れた環境で導きの地で起きることがある、描画リストがあふれるクラッシュの対策です。

### 概要

- ゲームが毎フレーム作る描画用のリストは、上限が 10000 個に決まっていて、超えるとクラッシュします。MOD を多く入れた環境では、導きの地でこの上限を超えてクラッシュすることがあります。
- 起動時に、この上限を `Entries`（初期値 `20000`）に引き上げます。書き換えるのはメモリ上の値だけで、exe ファイルは変えません。

### 使い方

- 導入するだけで動きます。キー操作は要りません。
- 上限を変えるのは起動時の 1 回だけです。止めたいときは `Enabled` を `false` にして起動し直してください。
- `F5` の設定メニュー：この起動で上限を引き上げたか（何個にしたか）を、ゲームの中で確かめられます。上限は起動時に 1 回だけ変えるので、メニューからは切り替えられません。

### 主な設定

- `Entries`（初期値 `20000`）：描画用のリストの上限です。10000〜30000 で 1000 単位に丸め、`20000` でメモリが約 1 MB、`30000` で約 2 MB 増えます。
- `Enabled`（初期値 `true`）：`false` にすると何も変えません。
- `WriteLog`（初期値 `false`）：`true` にすると、詳しいログを `nativePC\plugins\CSharp\DrawLimitRaise\logs\` に書きます。

全設定は上の英語の Settings の表にあります。

### マルチプレイ

- ほかのプレイヤーへの影響や、ゲーム上の有利はありません。
- 自分の画面の描画に使うリストを広げるだけで、通信では何も送らず、セーブデータにも触れません。

### 注意点

- `Entries` を超える数が必要になったときは、これまでどおりクラッシュします。
- 広げたリストの分のメモリを起動時に確保できないと、起動直後にクラッシュするおそれがあります。その場合は MOD を外すか、`Entries` を下げてください。
- 同じ箇所を書き換える別の MOD が入っていると、この MOD は何も変えません（理由は SharpPluginLoader のログに出ます）。
- 設定ファイルが書き間違いなどで読めないときは、その回は何も変えません。

### クレジット

- SharpPluginLoader（Fexty、MIT License）：https://github.com/Fexty12573/SharpPluginLoader

### 必要なもの

- Monster Hunter: World: Iceborne（PC / Steam）ver. 15.23（build 421810）
- SharpPluginLoader 2.0.0（https://github.com/Fexty12573/SharpPluginLoader）と .NET 8 ランタイム。ほかの版では一部の機能が止まることがあります。

### 導入

- SharpPluginLoader 2.0.0 を先に導入します。
- zip をゲームフォルダ（`MonsterHunterWorld.exe` のある場所）に展開し、`nativePC\plugins\CSharp\DrawLimitRaise\DrawLimitRaise.dll` の位置に置かれるようにします。
- 設定ファイル `nativePC\plugins\CSharp\DrawLimitRaise\DrawLimitRaise.json` は初回起動時に作られます。編集はゲームを閉じてから行ってください。

### 設定メニュー（F5）

- ゲーム中に `F5` を押すと、設定メニューが開きます。この MOD に入っているので、ほかに導入するものはありません。
- メニューには、導入している SharpPluginLoader の MOD がすべて並びます。LoneWolfYamamoto の MOD は、ほとんどがゲーム中にオン/オフと設定を変えられます。
- この作者の MOD を複数入れていても、メニューは 1 つだけです。
- 初めは英語で、画面の上で日本語に切り替えられます。各 MOD の設定画面も同じ言語になります。メニューのキー（`MenuKey`）、言語、変えた値は `nativePC\plugins\CSharp\ModMenuSettings\ModMenuSettings.json` に残ります。自分の設定画面を持つ MOD の設定は、その MOD の json に残ります。
- メニューで変えた値は、MOD の設定ファイルを書き換えても、次の起動でまた使われます。変えるときはメニューで変え直すか、ゲームを閉じて `ModMenuSettings.json` を削除してください。

### 削除

- ゲームを閉じて `nativePC\plugins\CSharp\DrawLimitRaise` フォルダを削除します。
- この作者の MOD をすべて削除したら、`ModMenuSettings` フォルダも削除できます。

### 注意

- 非公式の MOD です。Capcom および Nexus Mods とは関係ありません。Monster Hunter は株式会社カプコンの商標です。
- ゲームの実行中にメモリ上の値を読み書きします。セーブデータのバックアップを取り、自己責任でお使いください。
- 無保証です。使用によって生じた損害について、作者は責任を負いません。

### ライセンス

- MIT License（Copyright (c) 2026 LoneWolfYamamoto）。ソース：https://github.com/LoneWolfYamamoto/DrawLimitRaise
