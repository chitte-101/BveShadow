# BveShadow: fixing the sun direction (route-absolute north, Sun{} block, inferred north)

Status: design only, no code written. Base for the work: branch `vehicle-lights` (BveShadow-lights, which already contains master 3013fe7). Every line number below refers to that tree.
All user-facing strings are in plain Japanese, worded like the existing ProfileCompiler messages.

---

## 0. Summary

| Problem today | Fix |
|---|---|
| `yawDegrees = Settings.SunNorth + azimuth` (ShadowRenderer.cs:966) is applied in the ground-fixed anchor frame. That frame is the train block's frame at scenario start, and again after every jump (ShadowExtension.TrackAnchor resets `BaseToAnchor`). So "north" is the track direction where the run started, and it swings after a station jump. | Measure the anchor frame's heading against a **route frame**: the direction of BVE's own track before its first curve node. That frame is the same for every scenario and start position on the map. The heading of the track at any distance comes from integrating `MyTrack.Curves` (BVE's own data; see 1). |
| A single ini `SunNorth` for every route, and Tokyo latitude/longitude for every route. | A new `Sun{}` block in the route profile, with real map points `Point = <distance or "駅">, <lat>, <lon>;`. Two or more points give the north offset by a chord fit. One point plus `Bearing` also works. The points also give the latitude, longitude and time zone. |
| Routes with no profile get a meaningless north. | Infer north from the route's own `Light.Direction`, taken as the sun at the scenario start time. Log the result as **推定**. Unusable lights (straight down, BVE default, flat, night start) fall back to ini `SunNorth`, which is now read in the route frame. |
| Latitude is clamped to ±66. There is no southern hemisphere, no antimeridian wrap, and the time zone is fixed at 135°E. | Latitude can go to ±90, with polar day and night (atan2 sun formula). A southern-hemisphere site uses the opposite declination for each season name. Longitude differences are wrapped. `TimeZone` is the offset from UTC; when it is not written it is estimated from the longitude. |

---

## 1. Where to get the route-absolute track heading (IL findings)

From `BveTs6.il.txt` and `WrapTypes.6.0.xml`:

* `MyTrack` (orig `b3`), wrapper `BveTypes.ClassWrappers.MyTrack`, reached through `Scenario.Map.MyTrack`.
  * `Curves` (orig `c6 : b6`, a `List<db>` of `Curve` = orig `s`). Each node has `Location` (`db::v()`), `Curvature` (`s.a`, 1/m) and `Direction` (`s.b`, rad).
  * `c6.a(s)` (the add method) sets `node.Direction = prev.Direction + prev.Curvature * (node.Location - prev.Location)`. The constructor seeds the list with a node at −8.99e307 with curvature 0 and direction 0. **So `Direction` is the heading integrated from the start of the map, in radians, with 0 = the track direction before the first curve.** This is exactly the route frame.
  * `GetDirectionAt(int location)` (orig `a(Int32)`) returns `node.Direction + node.Curvature * (location - node.Location)` for the node at or before `location`. The argument is an `int` in metres.
  * `GetTransform(to, from)` (orig `b`/`a(Double,Double)`) chains `Matrix.RotationY(curvature*Δ)` and `Matrix.Translation((1-cos)/k, 0, sin/k)` (straight: `Translation(0,0,Δ)`), plus a y translation for the gradient. **The block frames are yaw-only**: there is no pitch and no roll.
* Transition curves are stored as one node per metre (the loop in `p` around IL 92300 adds an `s` node every metre, with interpolated curvature, and a sine form when `p.v == 1`). `Curve.Turn` (`ldstr "turn"`, IL 93373) is stored as a short arc of high curvature, at most 12.5 m on each side (`atan(slope)`, the IL around 93640). Both are therefore covered by plain curvature integration.
* At load, `StructureBlock.Direction` (orig `a5`, wrapper property `Direction`) is set to `MyTrack.GetDirectionAt(i*25)` for block i (IL 77199: `ldloc 5; ldc.i4.s 25; mul; callvirt b3::a(Int32); callvirt a5::a(Double)`). Each drawn block therefore already carries its absolute heading, and block i starts at i·25 m.
* Sign convention. SlimDX `RotationY(α)` maps +Z to (sin α, 0, cos α) under the row-vector convention, and a positive curvature translates toward +x. So **heading θ is measured clockwise from route +Z toward +X, seen from above**. The renderer's yaw uses the same convention (`toLight = (cos p·sin yaw, sin p, cos p·cos yaw)`). The real-world bearing (clockwise from north toward east) uses it too: map N to Z and E to X. This is a proper rotation, with no mirroring.
* `MapLight` (orig `bk`): pitch `c` defaults to 60° (1.0472 rad), yaw `d` defaults to 30°. `Transform = RotationX(pitch)·RotationY(yaw)`. `Apply()` sets the direction to `(0,0,1)·Transform` when `IsFixedToGround` is false (so the light follows the train's block), and to `(0,0,1)·(Transform·A_1)` when it is true. The default transform is how we tell "the route never set `Light.Direction`".

**Decision: integrate `MyTrack.Curves` ourselves, in managed double precision, at scenario load.** Do not depend on the stored `Direction` field. BVE's renderer places blocks by integrating curvature (GetTransform). The stored `Direction` is only built from list order, so a map with out-of-order statements could disagree with what is drawn. Cross-check our θ against `StructureBlock.Direction` for the drawn blocks once per session, and log the largest difference.

Rejected alternatives:
* Calling `GetDirectionAt` / `GetPosition` per query. The int argument truncates, the calls go through reflection, and there is no chord position in the route frame.
* Accumulating block world matrices at runtime. They only cover the drawn range, and the result would again depend on the start position.

### 1.1 Relating the anchor frame to the route frame

Let the anchor frame be ShadowRenderer's "stable" space, and let θ_A be the route heading of the anchor's +Z.

* The base (world) frame is the train block's frame (its world matrix is the identity, per TrackAnchor's comment). Its heading is θ_base = θ(25·trainBlockIndex) from our integration.
* `BaseToAnchor` (row vectors) maps base to anchor. The base's +Z in anchor coordinates is row 3, so yaw_in_anchor(base +Z) = atan2(M31, M33).
* **θ_A = θ_base − atan2(BaseToAnchor.M31, BaseToAnchor.M33)**.
* Recompute θ_A only when `Recorder.AnchorOrientationEpoch` changes (after a jump, a reset, or `StableAnchor = false`) and on the first frame. Otherwise keep it, so that the shadow map does not shimmer from float noise.
* Self-check, once per epoch. Compute θ_A a second time from the farthest drawn block (`blocks[max-1].WorldMatrix * BaseToAnchor`, with that block's θ(25·i)). If the two disagree by more than 0.5°, recompute with the yaw sign negated. If the negated version agrees, log 「線路の向きの符号が想定と逆でした。逆として使います。」 and use it. This guards the one IL fact that has not been confirmed in game.

---

## 2. Profile syntax: `Sun{}`

### 2.1 Placement and precedence

* `Sun{ … }` may be written at the **top of the file** or inside a **`Map "パターン"{ … }`** block. Anywhere else it is rejected through the existing `PlacesFor` path: 「『Sun』は Zone の中には書けません (ファイルの頭 か Map ブロック に書きます)。このブロックを飛ばします。」
* It may appear in any layer (L1 author, L2 `BveShadow.Routes\`, L4 `BveShadow.user.txt`). Among the files that match the scenario, **the highest layer wins as a whole block**. Points from different files are never merged. Within one file, a `Sun` in a matching Map block beats the top-level `Sun`.
* Two `Sun` blocks in the same place of one file: 「Sun は 1 つの場所に 1 つだけ書けます (12 行目)。この Sun を飛ばします。」
* Two files of the same layer, each with a matching Sun: use the first in catalog order, and log 「Sun が 2 つのファイルにあります (A.txt、B.txt)。A.txt の Sun を使います。」 at Warning level.
* `Sun "名前"{` → 「Sun に名前は書けません。名前を無視しました。」 (the same wording as Range).

### 2.2 Keys

```
Sun{
    Point     = <場所>, <緯度>, <経度>;        // 2 つ以上で北の向きを決める。何個でも
    Point     = <場所>, "<緯度>, <経度>";      // 地図から写した「緯度, 経度」をそのまま
    Bearing   = <方位>;                        // 点が 1 つのとき: その点で距離程が増える向きの方位
    Bearing   = <場所>, <方位>;                // 測った場所を書く形
    Latitude  = <緯度>;                        // 点を書かないときの場所 (太陽の通り道だけ)
    Longitude = <経度>;
    TimeZone  = <UTC との差>;                  // 9、-3、5.5、"UTC+9"、"+5:30"、"UTC-03:00"
    North     = <度>;                          // 上級: BVE の向きでの真北 (路線の初めの直線から時計回り)
    Fit       = Local | Global;                // 点が 3 つ以上のとき。既定 Local
}
```

`<場所>` (location) takes one of these forms:
* A number in metres (`12500`, `12500m`). The suffix `km` multiplies by 1000 (`12.5km`), and an Info note shows the converted value.
* A station name string (`"押上"`), matched with `StationMatcher` against the map's station list. Spaces and full-width characters are folded and bracketed suffixes are stripped, so `"天王寺"` matches `天 王 寺` and `"新木場"` matches `新 木 場（１）`. Wildcards are allowed (`"*梅田"` for Hankyu's `45/梅田(7)`). The position used is the stop position (`Station.Location`). Station names make one Sun block work across maps with different distance origins, as in KTKH and the Toei maps.

`<緯度>` / `<経度>`: see 3. `<方位>`: a number in degrees, clockwise from true north. Any finite value is wrapped to [0,360).

Which keys decide what:

| Written | North (ψ_N) | Site (lat/lon) |
|---|---|---|
| North | the value | Latitude/Longitude, else the ini values |
| ≥2 usable Points | chord fit (5.2) | interpolated along the distance (5.4) |
| 1 Point + Bearing | θ(L) − bearing | that point |
| Bearing(s) + Latitude/Longitude, no Point | θ(L_b) − bearing; a Bearing without a location → warning, skipped | Latitude/Longitude |
| only Latitude/Longitude/TimeZone | not decided here → inference (6), then ini | Latitude/Longitude |

Conflicts produce warnings and the stronger source is used. The order is Points > Bearing > North:
* 「点が 2 つ以上あるので、Bearing は使いません (5 行目)。」
* 「Point から北の向きを決めたので、North は使いません。」
* 「Point の緯度と経度を使うので、Latitude と Longitude は使いません。」

### 2.3 Parse grammar for `Point` (number of values decides the form)

* 3 values: `<場所>, <緯度>, <経度>`
* 2 values: `<場所>, "<緯度>, <経度>"`. The second value must be a String that contains exactly one separator (`,`, `，`, `、`, or whitespace between two coordinate forms).
* Anything else: 「Point には 場所 (距離程か "駅名")、緯度、経度 を書きます (例: Point = "押上", 35.7106, 139.8128;)。この点を飛ばします。」

Ranges (`9-11`) and groups `( … )` are rejected: 「Point の値に範囲や組は書けません。この点を飛ばします。」

### 2.4 Lexer and parser limits that shape the syntax (no lexer change)

* Unquoted tokens: signed decimals (`-33.8688`) and decimals with a hemisphere suffix (`35.68N`, `139.77E`). The lexer already puts trailing letters in `Suffix`.
* **Everything else must be quoted**: prefix letters (`N35.68`, which would lex as identifier `N35` + `.68`), `北緯`, and `°′″`/`度分秒` (Japanese text and `°` are `Invalid` outside strings, which is a fatal error).
* Small parser change, for messages only. When `Unexpected()` meets an `Invalid` token that is one of `° º ˚ ′ ″ 度 分 秒 北 南 東 西`, the fatal message gets a hint: 「…使えない文字『°』があります。度分秒や北緯・東経は "…" で囲んで書きます (例: "北緯35度40分52秒")。」. When `ParseValues` throws 「「;」がありません。」 right after a String that contains `°`, `度` or `'`, append 「秒を " で書くと文字列がそこで終わります。秒は ″ か '' か 秒 で書きます。」 (this catches Google-Maps DMS such as `35°40'52.4"N` pasted inside quotes). Both stay fatal, as the existing rules require.
* A leading `+` outside a string is an expression symbol, so it is fatal. Extend the same hint: 「+ は書かずに数だけを書きます (TimeZone = 9; か "UTC+9")。」

### 2.5 Compiler wiring (ProfileCompiler)

* Add `Context.Sun` with its entries in `AssignWords` (`Point, Bearing, Latitude, Longitude, TimeZone, North, Fit`), `BlockWords` (none), `PlaceNames` (`"Sun"`) and `InsideNames` (`" Sun の中"`). Add `"Sun"` to `BlockWords` for the Top and Map contexts, and give `BlockForm("sun")` the value `"Sun{ Point = …; }"`.
* `CompileTop` / `CompileMap`: `case "sun": CompileSun(node, condition)`.
* `RailSimMessage`: remove `Sun` from the environment-word rejection when it is a **block**. The assignment form `Sun = …;` keeps a message: 「『Sun』は Sun{ Point = …; } の形で書きます。この文を飛ばします。」. Inside `Sun{}`, the RailSim keys `LensFlare` (block), `Color`, `Size`, `Texture`, `Direction` give 「『Size』は RailSim の環境プラグインの Sun の語です。BveShadow の Sun{} には Point、Bearing、TimeZone などを書きます。」. All other unknown keys go through the normal `Reject` with a suggestion (`Suggest` over the Sun AssignWords).
* `EnvInfo` message: 「『EnvInfo』は使えません。緯度と経度は Sun{ Point = …; } か Sun{ Latitude = …; Longitude = …; } で書きます。」
* IniKeyCatalog: change `SunLatitude`, `SunLongitude`, `SunNorth` and `TimeZoneMeridian` from `RouteFactLater` to a new kind `RouteFactSun`, whose author message is 「『SunLatitude』は BveShadow.ini のキーです。路線の指定では Sun{ Latitude = …; } か Sun{ Point = …; } で書きます。」. For `SunNorth` the hint names `Sun{ Point … }` / `North`. For `TimeZoneMeridian` it names `Sun{ TimeZone = …; }`. Update `RouteSettingsTests` line 366.
* The model (ProfileModel.cs) gains `RouteProfileFile.Suns : List<SunSpec>`, where each spec carries its `MapCondition`, `Line`, `Layer` and lists of `SunPointSpec { Line, double? Location, string Station, double Lat, double Lon, string SourceText }` and `SunBearingSpec { Line, double? Location, string Station, double Degrees }`, plus `double? Latitude, Longitude, UtcOffset, North`, `SunFit Fit`. Coordinates are parsed during compilation, so syntax errors carry line and column. Stations are resolved later, per map, in `SunResolver`.

---

## 3. Coordinate syntax (Core/Sun/GeoCoordinate.cs, pure)

`static bool TryParse(ProfileValue v, CoordinateAxis axis, out double degrees, out CoordinateNote note, out string error)`. The axis is Latitude or Longitude. A string goes through the same scanner after folding: full-width to half-width (reusing `ProfileLexer.Fold`), `．` to `.`, `ー`/`−` to `-`.

```
coord   := ws* [hemi] ws* [sign] dms ws* [hemi] ws*
hemi    := N | S | E | W | 北緯 | 南緯 | 東経 | 西経            (case-insensitive; at most one in total)
sign    := "-" | "+"
dms     := num [degU] [ ws* num minU [ ws* num secU ] ]
         | num ws+ num [ ws+ num ]                          (space-separated "35 40 52.3")
degU    := ° | º | ˚ | 度 | d
minU    := ' | ′ | ’ | ‘ | 分 | m
secU    := ″ | ” | “ | '' | 秒 | s
num     := digits [ "." digits ] | "." digits
```

Rules and the plain-Japanese errors (each one skips that Point / key; the message names the text the author wrote):

| Case | Result |
|---|---|
| Only the last component may have decimals (`35.5度20分`) | 「『35.5度20分』は読めません。小数は最後の数 (秒か分) にだけ付けます。」 |
| Minutes or seconds ≥ 60 | 「分と秒は 60 より小さい数で書きます (『35度75分』)。」 |
| Sign and hemisphere together (`-35S`, `"-35 北緯"`) | 「『-35S』は符号と南緯 (北緯) の両方があり、向きが決まりません。どちらか一方で書きます。」 |
| Both a prefix and a suffix hemisphere | 「『N35.6N』は北緯・南緯を 2 回書いています。」 |
| Wrong axis letter (E/W/東経/西経 on the latitude) | If the *other* value has N/S, swap them and warn 「緯度と経度が逆の順に書かれていたので入れ替えました (1 つ目は緯度、2 つ目は経度です)。」; otherwise 「1 つ目は緯度です。『139.7E』は経度のようです。」 |
| \|lat\| > 90 | If there is no hemisphere and \|lon\| ≤ 90: 「緯度は −90〜90 度です。『139.76, 35.68』は緯度と経度が逆の順のようです (1 つ目が緯度)。」; else 「緯度は −90〜90 度で書きます (『95』)。」 |
| Longitude in (180, 360] | Normalize to (−180,180], with Info 「経度 200 度を −160 度 (西経 160 度) として読みました。」 |
| \|lon\| > 360 | 「経度は −180〜180 度で書きます (『400』)。」 |
| Anything unparsable | 「『35°40』を緯度として読めません。書き方の例: 35.6812 / 35.6812N / "北緯35度40分52秒" / "35 40 52.3"。」 |
| A suffix other than N/S/E/W on an unquoted number (`35.68X`) | 「『35.68X』の X は読めません。北緯・南緯は N / S、東経・西経は E / W で書きます。」 |

`N`/`S` invert the sign for latitude, and `E`/`W` do the same for longitude. `北緯` and `東経` are positive. Accepted examples, all equal to 35.681 2: `35.6812`, `35.6812N`, `"N35.6812"`, `"北緯35.6812"`, `"35°40'52.32\"…"` (not possible because of the `"`), `"35°40′52.32″N"`, `"35度40分52.32秒"`, `"35 40 52.32"`, `"35d40m52.32s"`, `"３５°４０′５２．３２″"`.

`TimeZone` (Core/Sun/UtcOffset.cs): a number of hours (−12…+14, step 0.25), or a string `[UTC|GMT] (+|-) h[:mm]` or `h.hh`. Errors:
* 「TimeZone は UTC との差を時間で書きます (例: TimeZone = 9; TimeZone = "UTC+5:30";)。」
* 「TimeZone は −12〜+14 時間です (『15』)。」
* Minutes not in {00, 15, 30, 45}: Info only, value used.

When TimeZone is not written but the longitude comes from the Sun block, the offset is estimated from a small table, falling back to round(lon/15), and logged 「(経度から推定)」:

| Box | Offset |
|---|---|
| Japan: lat 20…46, lon 122…154 | +9 |
| Korea: lat 33…39, lon 124…131 | +9 |
| China, Taiwan, HK: lat 18…54, lon 73…123 | +8 |
| India: lat 6…36, lon 68…98 | +5.5 |
| Central Europe: lat 36…60, lon −10…19 (excluding the UK, Ireland and Portugal box lat 36…61, lon −11…2 → 0) | +1 |
| else | round(lon/15), clamped to −12…14 |

Summer time is not modelled. The author writes the offset the timetable's clock uses (for example 11 for Sydney in January). This goes in the docs.

---

## 4. Season names, latitude ±90, polar day/night, antimeridian

* **Hemisphere.** `SunSeason` still gives δ_season ∈ {0, +23.44, −23.44}. The applied δ = δ_season if lat_site ≥ 0, else −δ_season. So "summer" means the local summer. At exactly 0°, the northern convention is used and logged. Put this in a single helper, `SunSeasonMath.Declination(season, latitude)`, used by ShadowRenderer, `ShadowExtension.Profile.SunSin` and `MaterialAlpha`.
* **SunPath.Compute**, rewritten in atan2 form (Core/ShadowMath.cs):
  * H = wrap180((solarHours − 12)·15°). Today's `hours−12` is not wrapped, so a solar time of 24.3 h gives hour angle 184.5° and the "afternoon" branch flips the azimuth.
  * sin h = sinφ sinδ + cosφ cosδ cosH
  * az = atan2(−cosδ·sinH, sinδ·cosφ − cosδ·sinφ·cosH), normalized to [0,360).

  This has no singularity at the zenith in the tropics or at the poles (at φ = ±90 it reduces to az = H+180 or −H, measured from the local meridian). The acos branch and its 1e-6 special case go away.
* **Latitude clamp**: `SunLatitude` changes from Clamp(−66, 66) to Clamp(−90, 90). The Sun block allows ±90.
  * Polar day: h stays above 0 all day, and the existing pitch floor `max(h, 1.5)` and the day cycle work unchanged.
  * Polar night: h < 0 all day, so the day cycle gives night all day. Nothing else needs to change.
  * The Point fit refuses a centroid within 0.01° of a pole: 「極点の近くでは北の向きが決まりません。North で書きます。」
* **Solar time**: solarHours = clock + wrap180(lon − 15·utcOffset)/15. This fixes Fiji (lon −179.9 with tz +12 gives an offset of +0.007 h, not −23.99 h), and also Tonga (+13) and Kiribati (+14).
* Longitudes are interpolated along the route on the wrapped difference, and all chord vectors are computed in 3-D, so the antimeridian needs no special case (5.2).

---

## 5. Math

Definitions (degrees in the text; the code uses radians internally):
* θ(L): BVE route-frame heading of the track at distance L (clockwise from route +Z).
* β: true bearing (clockwise from north).
* **ψ_N**: the route-frame yaw that points to true north. A direction with bearing β has route yaw ψ_N + β. ini `SunNorth` keeps this meaning, but now in the route frame: "north is at BVE yaw SunNorth".
* Sun yaw in the anchor frame: **yaw_anchor = ψ_N(L_train) + SunNorthTrim + az − θ_A**. This replaces line 966.

### 5.1 Track geometry (Core/Sun/TrackGeometry.cs, pure)

* Input: (location, curvature) pairs from `MyTrack.Curves`, skipping the −8.99e307 seed. Sort them stably by location; on equal locations the later one wins, as in BVE.
* θ before the first node = 0, and θ_{i+1} = θ_i + k_i (s_{i+1} − s_i).
* Position, exact per constant-curvature segment, with d = Δs, a = k·d:
  * Δx = d·sinc(a/2)·sin(θ_i + a/2)
  * Δz = d·sinc(a/2)·cos(θ_i + a/2)
  * sinc(u) = sin u / u, with a series when \|u\| < 1e-4.
* Prefix arrays (s_i, k_i, θ_i, x_i, z_i) make `HeadingAt(L)` and `PositionAt(L)` O(log n). Positions before the first node are a straight line through the origin at L = 0.
* Size: about one node per metre inside transitions, so a 150 km route has under 100k nodes, which takes a few ms at load.
* Reading the nodes: `Scenario.Map.MyTrack.Curves`, then `Curve.FromSource(node).Location / .Curvature` through BveTypes. Wrap it in try/catch. If the read fails, θ is unknown and the site's north source becomes **legacy** (today's behaviour), logged as 「線路の形を読めなかったので、北の向きは今までどおり (走り始めの線路の向き) です。」

### 5.2 Chord fit from Points

Positions:
* BVE: b_j = PositionAt(L_j), written as the complex number c_b = z + i·x.
* Real: use 3-D unit vectors v_j from (φ, λ) and the tangent basis at a reference point m:
  * E_m = (−sinλ_m, cosλ_m, 0)
  * N_m = (−sinφ_m cosλ_m, −sinφ_m sinλ_m, cosφ_m)
  * The ENU offset of j is R·((v_j − v_m)·N_m, (v_j − v_m)·E_m), with R = 6 371 000 m, written c_r = n + i·e. For distances under 1000 km, the chordal-projection error is < 0.1 %.

With this complex convention, arg(c) is the yaw or bearing directly, so BVE ≈ e^{iψ}·real.

* **Global fit** (always computed; used as the answer for `Fit = Global` and for the checks). Center both sets on their centroids, with the tangent point m = the real centroid. Then:
  * ψ_G = arg Σ c_b,j·conj(c_r,j)
  * scale s = \|Σ c_b conj(c_r)\| / Σ\|c_r\|²
  * per-point residual r_j = \|c_b,j − e^{iψ_G} c_r,j\| (rotation only, scale 1)
* **Local fit** (the default when there are ≥3 points, `Fit = Local`):
  * Walk the points sorted by L. Form segments between consecutive points, skipping intermediate points until the real chord is ≥ 1 km.
  * For each segment, use the tangent point at its midpoint: ψ_j = arg(Δc_b·conj(Δc_r)) at L_mid,j.
  * ψ_N(L) is piecewise linear in L through the (L_mid,j, ψ_j) knots, unwrapped relative to ψ_G and clamped beyond the end knots.
  * With exactly 2 points, ψ_N is constant (= ψ_G).
  * This follows BVE alignments that drift by a few degrees along a long route, and the meridian convergence on long east–west routes (about 0.9° between Tokyo and Shizuoka).
* Accuracy (for the docs): δψ ≈ σ_pos / chord. With station stop positions and map coordinates both good to about 100 m, a 10 km chord gives about 0.6°.

Checks (warnings, all in plain Japanese):

| Check | Message |
|---|---|
| A station is not in this map | Info 「駅『横浜』がこのマップにないので、この点は使いません。」 (normal for profiles that cover several maps). It becomes a Warning only if fewer than 2 points remain: 「使える点が 1 つだけなので、Point からは北の向きを決めません (Bearing を足すか、もう 1 点書きます)。」 |
| A station name matches 2 or more stations | 「駅『沼津』はこのマップに 2 つあります (127450 m、127600 m)。初めのほうを使います。」 |
| A distance beyond the last curve node + 5 km, or before the first station − 5 km | Info 「距離程 250000 m はマップの線路の先です。直線が続くとして使います。」 |
| Two points within 1 m of each other | 「同じ距離程の点が 2 つあります (5 行目と 7 行目)。後の点を飛ばします。」 |
| All real chords < 1 km | 「点が近すぎて北の向きを決められません (いちばん遠い 2 点で 420 m)。1 km 以上離れた点を書きます。」 → Points give no heading |
| s outside [0.9, 1.1] | 「点の間の地図の距離 (12.4 km) と線路の上の距離 (9.8 km) が 21% 違います。点の距離程か座標を確かめてください。」 |
| r_j > max(300 m, 3% of span) | 「点『浅草』(8 行目) が、ほかの点から決めた向きから 640 m ずれています。座標か駅名を確かめてください。」 |
| Mirror: with ≥3 non-collinear points, the reflected fit (conj on BVE) has a residual < 0.5× the rotation fit's and the rotation fit's residual is > 5% of the span | 「点の並びが左右反転しているようです。緯度と経度、または距離程の向きの取り違えがないか確かめてください。」 |
| A segment ψ_j differs from ψ_G by more than 10° | 「『押上』〜『浅草』の区間だけ向きが 14 度ずれています。どちらかの点を確かめてください。」 |

### 5.3 One Point + Bearing, Bearing only, North

* `Bearing = β` with one Point at L: ψ_N = θ(L) − β. With several Bearings, ψ_N is the circular mean of θ(L_b) − β_b. A Bearing with no location uses the single Point's L.
* If \|curvature(L)\| > 1/800: Info 「Bearing を測った所はカーブの中です。直線の所で測ると誤差が小さくなります。」
* `North = ψ`: used as written (wrapped).

### 5.4 Site along the route

lat(L) and lon(L) are linear in L through the usable points sorted by L (lon on the wrapped difference), clamped outside. The time zone is constant: written, else estimated from the centroid longitude. Without Points: Latitude and Longitude from the block, falling back to the ini values per key, with Info 「Sun に Longitude が無いので、BveShadow.ini の SunLongitude (139.7) を使います。」. Both are evaluated per frame at the train's location (cheap).

---

## 6. Inferring north from `Light.Direction` (routes without a usable Sun heading)

The snapshot is taken once per scenario load. Capture it at the first main-pass frame where all of the following hold:
* the train's zone is not underground (ZoneState) and the route is not flat;
* θ_A is valid;
* the frame comes before any user jump (`Jumped` false) and within 30 minutes of game time after the start.

It records:
* t0 = the raw BVE clock (`TimeManager.TimeMilliseconds`, **without** SunClock/SunTimeOffset; the author's light belongs to the timetable's world) and L0;
* the **raw** route light. It must not be `Renderer.RouteLightDirection`: in day-cycle mode `ApplyBlockLight` has already replaced that with our own sun. Record `raw.Direction` at the top of `ApplyBlockLight` (when writeRoute) into a new `Renderer.RawRouteLightDirection`, and push it through the same view → stable transform the renderer uses for `bveTravel`. Call the result `t_A`;
* `MapLight.Transform` (default detection), FlatRoute, and fixed-to-ground.

Computation (Core/Sun/SunInference.cs, pure):
1. u = −t_A (toward the light). h_L = asin(u.y), yaw_L = θ_A + atan2(u.x, u.z).
2. Sun at t0 for the site at L0 and the active season's δ (hemisphere-mapped; δ = 0 if no season is set): (h0, az0).
3. **ψ_N = yaw_L − az0**, wrapped.

Unusable cases fall back to ini `SunNorth` in the route frame:

| Reason | Message |
|---|---|
| FlatRoute (no directional light) | 「太陽の北: 路線に向きのある光が無いので推定できません。BveShadow.ini の SunNorth (0 度) を使います。」 |
| Transform = RotX(60°)·RotY(30°) within 1e-4 (BVE default, route never set it) | 「太陽の北: 路線が光の向きを決めていない (BVE の既定の向き) ので推定できません。…SunNorth (0 度) を使います。」 |
| h_L > 80° (straight down; covers `Light.Direction(90,0)`) | 「…路線の光が真上から当たるので、北を推定できません。…」 |
| h_L < 2° (horizontal or from below; covers `Light.Direction(0,0)`) | 「…路線の光が水平に近いので、北を推定できません。…」 |
| h0 < 0 (start before sunrise or after sunset) | 「…始まりの時刻 (4:52) は太陽が地平線の下にあり、北を推定できません。…」 |
| h0 > 80° (sun near the zenith; azimuth unstable) | 「…始まりの時刻の太陽が真上に近いので、北を推定できません。…」 |
| No snapshot within 30 game-minutes (underground start and no surface reached) | 「…地上を走らないうちに推定をあきらめました。…」 |

When it succeeds, the log line is: 「太陽の北: 路線の光 (Light.Direction) から推定しました。始まりの時刻 6:42 の太陽 (方位 78.3 度、高さ 9.5 度) が路線の光の向き (高さ 30.0 度) にあるとして、真北は BVE の向きで 33.7 度です。実際の向きにするには、路線の指定に Sun{ Point = …; } を書きます。」. If \|h_L − h0\| > 30°, also log 「路線の光の高さ (60 度) と始まりの時刻の太陽の高さ (9 度) が大きく違います。推定した北は当てにならないかもしれません。」

Notes:
* The light is track-relative (not IsFixedToGround), so the inferred north depends on the scenario's start point, but not on later jumps. The snapshot is frozen for the session. This is what was agreed. Log the scenario and L0 so a user can see why two scenarios on the same route differ.
* The inference also runs if the user turns the season on later from the hub. The snapshot is captured regardless of the season, and ψ is computed lazily.
* Routes that move `Light.Direction` along the line (for example 70s_tokaido: (70,200), (70,150), (55,120)…) use only the start value. The docs recommend a Sun{} block.

---

## 7. Settings and runtime wiring

ini (ShadowSettings, BveShadow.ini comments, IniKeyCatalog as `Weather`):
* `SunNorthMode = auto | noinfer | ini | legacy` (default `auto`):
  * `auto`: profile → inference → ini.
  * `noinfer`: profile → ini.
  * `ini`: always the ini values (route frame).
  * `legacy`: the exact old formula in the anchor frame (an escape hatch, and a regression oracle for the tests).
* `SunNorthTrim` (deg, −180…180, default 0): added to every source. This is the knob for the settings hub (`TrialSettingsModel` "北の向き" becomes "北の向きの補正"; the hub shows the active source as a read-only line).
* `SunLatitude` clamp ±90. `SunNorth` now means route frame; this goes in the ini comment and the changelog: 「走り始めの線路の向きではなく、路線の初めの直線の向きから測ります」.

New Core types (all unit-testable, no BVE references): `GeoCoordinate`, `UtcOffset`, `TrackGeometry`, `SunResolver` (SunSpec + TrackGeometry + StationPoints → `SunSite` + diagnostics), `SunSite` (`NorthAt(L)`, `LatitudeAt(L)`, `LongitudeAt(L)`, `UtcOffsetHours`, `Source {Profile, Inferred, Ini, Legacy}`, `Describe()`), `SunInference`, `SunSeasonMath`.

Glue (new partial `ShadowExtension.Sun.cs`):
* At scenario load: build TrackGeometry. `SunResolver` runs even with no profile files, so that the inference and ini sources still get a site. It is called next to `ZoneResolver` and reuses `ReadStationPoints`.
* In TrackAnchor: compute θ_A on epoch change (1.1) and pass `Recorder.AnchorHeading` and `TrainHeading` to the renderer.
* Inference snapshot (6).

ShadowRenderer (around line 957):
* solarHours = SceneTimeHours + wrap180(site.Lon(L) − 15·site.Utc)/15.
* δ from `SunSeasonMath`.
* yaw from 5. When `!hasStableSpace` but `StructureView` exists, compute the sun in the train-block frame instead (yaw_block = ψ_N + az − θ_base, transformed with `StructureView*view`), so that the fallback no longer pins the sun to the camera.
* `legacy`: old code.
* `ShadowExtension.Profile.SunSin` (line 784) and `MaterialAlpha` use the site's lat/lon/tz.

`LightYaw` (the `LightOverride` / FlatLightSun direction) is anchor-relative today and swings after jumps in the same way. **Proposal (needs the user's yes): measure it in the route frame too** (yaw_anchor = LightYaw − θ_A). It is a one-line change once θ_A exists.

Merge note: BveShadow-quality changes the same ShadowRenderer block (its line 1069/1075, same text). The renderer change is about 15 lines and the rest is new files, so the conflict will be small. Land this after shadow-quality merges, or rebase it.

---

## 8. Logging

Main log (`Log.Write`), once at load:
* Profile: 「太陽の向き: 路線の指定「KTKH_浅草線.txt」(BveShadow.Routes、5 行目) の Sun から決めました。使った点 4 つ (押上 13020 m、泉岳寺 23110 m、品川 24300 m、横浜 47200 m)、真北は BVE の向きで 31.2 度 (区間ごと 29.8〜33.0 度)、点のずれ 最大 120 m、距離の比 0.99。緯度 35.47〜35.71、経度 139.62〜139.81、UTC+9 (書いた値)。」
* Inference (6), ini: 「太陽の向き: 路線の指定に Sun が無く、推定もしないので、BveShadow.ini の値を使います (真北 0 度、緯度 35.7、経度 139.7、標準時 135 度)。」
* Legacy: 「…SunNorthMode = legacy なので、今までどおり走り始めの線路の向きから測ります。」
* Track: 「線路の形: カーブの節 18342 個、0〜48210 m。ブロックの向きとの差 最大 0.003 度。」

All profile diagnostics go through the existing ProfileDiagnostics with file and line, so they show up in the same report as Zone errors.

`scene.txt`: a new section written by `WriteSceneReport`, next to the existing 「季節から求めた太陽」 line.

```
[太陽の向き]
出どころ: 路線の指定 (KTKH_浅草線.txt 5 行目、点 4 つ、Fit = Local) | 推定 (路線の光、6:42、距離程 13020 m) | ini | 従来
真北の BVE の向き: 31.2 度 (この距離程)、補正 SunNorthTrim 0 度
場所: 北緯 35.6602、東経 139.7512、UTC+9 (書いた値 / 経度から推定)
自列車: 距離程 18234.5 m、線路の向き BVE 151.0 度 = 真北から 119.8 度 (東南東)
地面に固定した座標系: BVE の向き 140.3 度 (epoch 7、確かめ 0.01 度)
太陽: 時計 7:12、太陽の時刻 7:31、赤緯 -23.44 (winter、北半球)、方位 121.5 度、高さ 9.8 度
点: 押上 13020 m 35.7106/139.8128 ずれ 64 m | 泉岳寺 … | 品川 … | 横浜 …
```

The "track bearing from true north" line is the user's check: at a known straight, compare it with a map.

---

## 9. Tests (xUnit, tests/BveShadow.Tests)

`GeoCoordinateTests`:
* Every accepted form gives the same value to 1e-9: decimal, signed, N/S/E/W suffix and prefix, 北緯/南緯/東経/西経, DMS with each unit set, space-separated, full-width.
* `"35.68, 139.76"` in the 2-value Point form.
* Every error row in 3 gives its exact message string.
* The swap-by-hemisphere rule.
* Longitude normalization (200 → −160).
* ±90 accepted, 90.0001 rejected.

`UtcOffsetTests`:
* Parse forms; range errors.
* Estimation boxes: Tokyo +9, Ishigaki (124.2) +9 (where round(lon/15) would give 8), Shanghai +8, Mumbai +5.5, Paris +1, London 0, Jakarta +7, Sydney +10.

`SunPathTests` (extend `ShadowMathTests`):
* The atan2 form matches the old acos form at Tokyo for H ∈ [−179, 179] to within 1e-6°.
* Wrapping: hours 24.3 and 0.3 give the same azimuth.
* Lat −35, δ = −23.44 at noon: az = 0 (north).
* Lat 80, summer, midnight: h > 0 and az ≈ 0. Lat 80, winter, noon: h < 0.
* Lat 90: az = H+180.
* Equator, equinox noon: h = 90 with no NaN.
* Solar time across the antimeridian: Fiji (−179.9, +12) and Kiribati (+14).

`SunSeasonMathTests`: summer at lat −33.9 gives −23.44; lat 0 uses the northern convention.

`TrackGeometryTests`:
* Straight line.
* A full circle closes to the origin within 1e-6 m.
* Arc chord vs closed form.
* A 1 m-node transition (clothoid) against numeric integration.
* A Turn arc.
* Out-of-order nodes are sorted.
* Equal locations: the later node wins.
* `HeadingAt` agrees with the BVE Direction recurrence for in-order lists.

`SunResolverTests` (synthetic routes):
* Build a track, choose ψ_true, and generate lat/lon for stations by rotating the BVE positions into ENU around a real anchor (Tokyo).
  * ψ is recovered within 0.01° for 2 points and for ≥3 points (Global and Local).
  * Local follows a deliberate 3° drift.
* 100 m noise gives < 1° error on a 10 km chord.
* A southern-hemisphere site (Sydney) and a site across the antimeridian (Fiji).
* One Point + Bearing; Bearing with Latitude only; North only.
* Precedence messages: Points beat Bearing, Points beat North, and Points' lat/lon beat Latitude.
* A missing station gives Info, and a Warning when fewer than 2 points remain.
* A duplicate station gives the "2 つあります" message.
* Scale, outlier, mirror and segment-disagreement warnings.
* Pole refusal.
* Layer precedence: an L4 Sun beats an L2 Sun, with no merging, and a Map-block Sun beats the top-level Sun.

`SunInferenceTests`:
* A synthetic light at the computed sun of t0 gives ψ back exactly.
* Every unusable reason: flat, default 60/30, pitch 90, pitch 0, night start, zenith.
* The elevation-mismatch note.
* θ_A extraction from a `BaseToAnchor` with a known yaw, plus the sign self-check (a flipped sign is detected).

`ProfileCompilerTests`:
* Sun accepted at the top level and inside Map; rejected in Zone, Structure and Range with exact messages.
* Two Suns in one place.
* `Sun "x"{`.
* RailSim keys inside Sun.
* Update `RailSimWordsAreAcceptedWithWarning`: `Sun{ Size = 1; }` now gives the RailSim-Sun-key message.
* The `EnvInfo` and `RouteFactSun` messages.

`ProfileParserTests`: the fatal-message hints for `°`/`北緯` outside quotes, `"` inside DMS, and a leading `+`.

Renderer regression:
* A pure helper `SunYaw.Compute(source, ψ, trim, az, θ_A, legacyNorth)`: `legacy` returns exactly the old value.
* `auto` with ψ = θ_A reproduces the old result.

Samples test (alongside `VehicleSamplesTests`): every file in `samples/BveShadow.Routes` compiles with no warnings, and every Sun has ≥2 points or a template comment.

---

## 10. Samples (e). Routes found in G:/Documents/BveTs/Scenarios (by scenario count)

KTKH (39), 南海高野線 (36), 新浜線 架空 (53+), 阪和・関西空港線 (29), 中央西線 (17), 武蔵野・京葉 (16), 東海道線 70s (13), 京成本線 (22+), 阪急 L53 (20+), 副都心線 (11), 西武池袋線 (11), 北乃島線 架空 (11), 阪急神戸 BVE5.6 (8), 東京モノレール (14), 有楽町線 (7), りんかい線 (7), 東武東上線 (12), Yellow Line (Jakarta, southern hemisphere). The station names below were checked against each route's station list (as StationMatcher folds them).

**Coordinates.** These are approximate station coordinates from public map knowledge, which I expect to be within about 150 m. **They are not survey values.** With long chords (≥ 8 km) they give better than 1–1.5°. Each file says so in its header, and `scene.txt` shows the residuals, so a wrong value shows up. For routes where I am not confident, the file is a commented template. Fictional routes get no file: inference handles them, and the docs show `North =` for authors.

**KTKH**: added to the existing `samples/BveShadow.Routes/KTKH_浅草線.txt`, which already has the Target, to avoid a second same-layer Sun.

```
// ---- 太陽の向き (路線の事実) ------------------------------------------
// 停止位置と地図の駅の座標 (概略、誤差 150 m ほど)。マップに無い駅の点は使いません。
Sun{
    Point = "押上",     35.7106, 139.8128;
    Point = "泉岳寺",   35.6384, 139.7400;
    Point = "品川",     35.6285, 139.7387;
    Point = "京急川崎", 35.5328, 139.7003;
    Point = "横浜",     35.4658, 139.6223;
    TimeZone = 9;
}
```

New files, each with a PluginHeader (PluginType = Route) and a Target:

`東海道線_70s.txt`: `Target{ Map = "70s_tokaido\maps\*.txt"; }`
```
Sun{
    Point = "東京",   35.6812, 139.7671;
    Point = "横浜",   35.4658, 139.6223;
    Point = "小田原", 35.2564, 139.1553;
    Point = "熱海",   35.1037, 139.0778;
    Point = "静岡",   34.9719, 138.3890;
    TimeZone = 9;
}
```

`阪和線_iz.txt`: `Target{ Map = "iz_hanwa_5X\iz_阪和・関西空港線_5\*\*.txt"; }`
```
Sun{
    Point = "天王寺",   34.6466, 135.5140;
    Point = "和歌山",   34.2323, 135.1910;
    Point = "関西空港", 34.4326, 135.2440;   // 関西空港線のマップ用 (和歌山の無いマップ)
    TimeZone = 9;
}
```

`中央西線_kuusemi.txt`: `Target{ Map = "kuusemi\Chuo West Line\*.txt"; }`, with points 名古屋 35.1709, 136.8815 and 多治見 35.3330, 137.1322.

`有楽町線_40winks.txt`: `Target{ Map = "40winks\Yurakucho_beta\map\*.txt"; }`, with points 和光市 35.7881, 139.6124; 池袋 35.7298, 139.7108; 有楽町 35.6752, 139.7630; 新木場 35.6461, 139.8271.

`りんかい線_TWR.txt`: `Target{ Map = "TWR東京臨海高速鉄道りんかい線\map\*.txt"; }`, with points 新木場 35.6461, 139.8271 and 大崎 35.6197, 139.7286.

`阪急神戸線_BVE56.txt`: `Target{ Map = "hankyu\kobe\*.txt"; }`, with points "*神戸三宮" 34.6945, 135.1956 and "*梅田" 34.7052, 135.4985. The map's station names carry prefixes such as `--/神戸三宮` and `45/梅田(7)`.

`副都心線_shuttle.txt`: `Target{ Map = "shuttle\fukutoshin\*\*.txt"; }`, with points 池袋 35.7298, 139.7108 and 渋谷 35.6590, 139.7027. The chord is only 8 km; the header comment says the error is up to about 1.5°.

Templates, all lines commented with `// Point = "駅", 緯度, 経度;` and the stations listed from the map so the user only fills in numbers:
* 南海高野線 (`Nankai_Semboku\Koya_Line\*.txt`: なんば … 百舌鳥八幡)
* 京成本線 (`se\Map\*.txt`: 京成高砂 … 宗吾参道)
* 西武池袋線 (`nanakuro\SEIBU_IKE\*Map*.txt`)
* 武蔵野・京葉線 (`maihime\musashino_keiyo\*.txt`)
* 東京モノレール (`shuttle\tmk\*\map*.txt`)
* 東武東上線 (`tobu_TJ\*.txt`)
* 新京成線 (`Shin_Keisei\*.txt`)
* Yellow Line. The template is active for the site only: `Latitude = "6.2S"; Longitude = "106.8E"; TimeZone = 7;`, which are city-level values I am confident about. Points are commented. It doubles as the documented southern-hemisphere example (SunSeason = summer gives δ = −23.44).

Docs: a new chapter "太陽の向き (Sun)" in `docs/author-syntax.md` covering:
* the keys table, the coordinate forms and the accuracy guidance;
* "距離程が増える向き" for Bearing;
* the precedence table;
* the inference and its limits;
* the scene.txt check.

The table at line 780 (路線の事実 v1 未対応) and the `EnvInfo` row at line 802 change with it.

---

## 11. Implementation order

1. Core math: `SunPath` atan2 + wrap, `SunSeasonMath`, the solar-time wrap and the ±90 clamp, with tests. This step does not change behaviour at Tokyo.
2. `TrackGeometry` + tests.
3. `GeoCoordinate`, `UtcOffset` + tests.
4. Model, ProfileCompiler `Sun`, IniKeyCatalog, parser hints + tests.
5. `SunResolver`, `SunSite`, `SunInference` + tests.
6. Glue: curve read at load, θ_A in TrackAnchor with the self-check, the raw light capture, the renderer yaw, SunSin/MaterialAlpha, ini keys (`SunNorthMode`, `SunNorthTrim`), the hub item.
7. Logging, the scene.txt section.
8. Samples, docs, ini comments.

**The user must check in BVE (I could not run it):**
* The θ_A sign self-check never fires.
* scene.txt "真北から" matches the map on a straight.
* After a station jump on KTKH, the shadows keep the same real-world direction.
* An iz_hanwa scenario infers a plausible north from its computed `Light.Direction`.

## 12. Open decisions for the user

1. `LightYaw` (LightOverride / FlatLightSun) in the route frame too (recommended), or left start-relative.
2. `SunNorth` semantics move to the route frame (recommended; the old meaning is reachable only through `SunNorthMode = legacy`).
3. Inference per scenario start as agreed, or cached per route so all scenarios on a map share one inferred north. Caching needs a small cache file in the extension folder.
4. Equation of time is still ignored (±16 min; spring and autumn share δ = 0 but differ by about 15 min). This could be added per season name later.
5. The sample coordinates are approximate and come from memory. Should the user, or a map lookup, confirm them before they ship?
