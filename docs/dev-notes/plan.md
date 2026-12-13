# BveShadow next release: merge, sunset darkness, sun direction, single-DLL drop-in, docs, package (plan)

Written 2026-11-02. Planning only: no worktree was changed, BVE was not launched, nothing was written outside
C:/Users/user/AppData/Local/Temp/shadow-next.

**Starts after** the shadow-quality workflow has committed its stages 3-7
(C:/Users/user/AppData/Local/Temp/shadow-quality/plan.md) and its worktree is clean.

Inputs (all in C:/Users/user/AppData/Local/Temp/shadow-next):
- `season-darkness.md`: root cause and fix of "the darkness does not stay after a season change at evening".
- `sun-direction.md`: route-absolute north, the `Sun{}` block, inferred north.
- `dropin-and-merge.md`: single-DLL drop-in (part A) and combining the branches (part B).

Every step below is sized for one agent: implement, build, test, commit, and append a section to
C:/Users/user/AppData/Local/Temp/shadow-next/results.md.

---

## 0. What was re-checked for this plan (2026-11-02, read only)

**Branches.** The tips are unchanged since the research notes:
- master = b83310e (BveShadow-fix)
- vehicle-lights = c52881e (BveShadow-lights)
- shadow-quality = 48fd7f9, with stage 3 still uncommitted (BveShadow-quality)

The quality workflow has not yet merged master in, as `dropin-and-merge.md` B5 step 3 recommends. Nothing in the quality
plan schedules that merge, so this plan assumes the merge happens **after stage 7** (B8, "plan B"). Step M1 checks this and
gets smaller if a merge already happened (see M1).

**Season-darkness claims.** All confirmed in the lights tree:
- The night clamp is `pitchDegrees = Math.Max(elevation, 1.5)` and `yawDegrees = Settings.SunNorth + azimuth`
  (ShadowRenderer.cs:964-965).
- `SetConstant(device, 14, …, SkyCover.MinTaps, 0)`: c14.w is free (SunProbe.cs:415).
- `target *= 1 - force;` is at SunProbe.hlsl:77.
- `season/fix.diff` is 92 lines and matches the note. Two files in it really do carry a BOM, which must not be applied.
- `season/repo/tests/BveShadow.Tests/SunsetProbeTests.cs` exists, and its csproj has the extra `SunProbe.hlsl` line.

**Sun-direction claims.**
- `SunLatitude` is clamped to −66…66 (ShadowSettings.cs:1801).
- `SunPath` uses `Math.Acos` (ShadowMath.cs:393).
- IniKeyCatalog lists SunLatitude, SunNorth, SunLongitude and TimeZoneMeridian as `RouteFactLater` (273-276).
- ProfileCompiler rejects `Sun` as a RailSim environment block (126).
- `StationMatcher` and `ZoneResolver.Stations` exist, and `BaseToAnchor` and `AnchorOrientationEpoch` exist.
- TrialSettingsModel has 「北の向き（度）」. RuntimeItemCatalog has no SunNorth row.
- In the IL dump, `b3::a(Int32)` → `a5::a(Double)` is the block-direction store, and WrapTypes maps `MyTrack`/`Curves`/`GetDirectionAt`.

**Drop-in claims.**
- `RegisterGroup` is called with orders 40 and 50 (RuntimeControls.cs:110-111).
- The 「影の画質」 help still says 「高いほど遠くまで影を出し…」 (RuntimeItemCatalog.cs:198).
- `Log.Initialize(directory)` is called in ShadowExtension.cs:82 and RenderCheck Program.cs:46.
- `tools/package.ps1` still ships `BveShadow.Vehicles\Presets\` as an active folder.

**New fact, not in the notes: the user's install is currently empty of BveShadow.**
- `C:\Users\Public\Documents\BveEx\2.0\Extensions` has no BveShadow.dll, ini or presets right now (folder changed
  2026-11-02 11:18).
- `LoadedExtensions.xml` still lists `Path="BveShadow.dll"` (directly in Extensions, enabled).
- BveVisualTool.dll and TsHud.dll there were replaced at 11:07 today.
- The last full BveShadow install is backed up at
  `C:\Users\Public\Documents\BveEx\2.0\_Release202611Backup\20261101-1200\` (BveShadow.dll, BveShadow.ini, BveShadow.rules.txt).
  That ini is byte-identical to `tools/ShadowBench/bench.ini`, and it has no `IniVersion`.

Consequences:
1. `dropin-and-merge.md` says "the user's live ini is present" and "the two preset files under Extensions are
   byte-identical"; both are true only of the past state. The note 「中身は同梱と同じです」 will not appear unless those files
   come back.
2. The hub harness (A5) must be re-run against the BveVisualTool.dll installed today. Copy it read-only into shadow-next;
   do not load it from the install folder.
3. The install step (K2) must back up and restore whatever is there at that time, and must not assume a previous BveShadow.

---

## 1. Decisions the user should make before the steps that need them

Each has a default. If the user has not answered when a step starts, the step uses the default and lists it in its
results.md section.

| # | Question | Needed by | Default (recommended) |
|---|---|---|---|
| Q1 | Fast-forward master to vehicle-lights (that is, accept the lights review)? | M1 | yes. Without it, no step can start. |
| Q2 | Add the optional pause row 「遠くの影」 (FarShadow auto/off)? | M2 | yes (dropin-and-merge B3 follow-up 2) |
| Q3 | Measure `LightYaw` (LightOverride / FlatLightSun) in the route frame too? | N7 | yes |
| Q4 | Should `SunNorth` mean "route frame" from now on (the old meaning only through `SunNorthMode = legacy`)? | N7 | yes |
| Q5 | Infer north per scenario start, or cache it per route? | N7 | per scenario. A cache needs a file, which breaks the drop-in rule "write nothing unless asked". |
| Q6 | Equation of time | – | not in this release |
| Q7 | Sample `Sun{}` coordinates: they come from memory (about 150 m). Ship them active, or only after checking? | N8 | Ship the routes whose coordinates are checked against a public source (for example GSI 地理院地図 or the operator's station pages) as active `Sun{}` blocks. Everything else ships as a commented template. Record the source in each file header. |
| Q8 | Route `Sun{}` facts: keep them as samples (inactive until copied into `BveShadow.Routes\`) or build them into the DLL like the vehicle presets? | N8, P2 | Keep them as samples (consistent with today's route samples). A DLL-only install then uses inference. The BVE check in section 9 says how to activate KTKH. |
| Q9 | Version string of the package | K1 | `0.1.9-preview.1` |
| Q10 | May an agent write to `C:\Users\Public\Documents\BveEx\2.0\Extensions` for the install? | K2 | no. The agent prepares the install and restore scripts, and the user runs them, or explicitly allows the agent in chat. |

---

## 2. Rules for every step

**Base and branches**
- Work on a new branch `release-next` in a new worktree, `G:/Claude/Release-202611/BveShadow-next`, created in M1.
- The worktrees BveShadow-fix, BveShadow-lights and BveShadow-quality are not edited. The only exceptions are the two git ref
  moves the plan names, and those only in M1 and K1.
- Each step starts with `git rev-parse --short HEAD` as its parent and records it.

**Commits**
- Use `git add -A && git -c user.name=chitte-101 -c user.email=337998932+chitte-101@users.noreply.github.com commit`.
- The subject is in Japanese, in the style of the existing log. The final line is
  `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Never push, amend, rebase or squash. Merges are merge commits.

**Code**
- C# 7.3, net48, TreatWarningsAsErrors, no per-frame allocation.
- Japanese XML doc and comments in the existing plain style. Every user-facing string is plain Japanese, worded like the
  existing ProfileCompiler messages.
- Keep file encodings. A file without a BOM stays without one, so check `git diff` for a changed first line. `season/fix.diff`
  is the known trap.
- Write files with Write/Edit. Bash heredocs lose backslashes here.
- Every new D3D9 resource is released in the existing release paths (device lost/reset).
- Keep these names and signatures:
  - `DrawBounds`;
  - `ShadowMath.IntersectsView(BoundingSphere, CameraProjection, float)`;
  - `ModelInfo.Draw(Device, SubsetInfo, ref ModelInfo)`;
  - `DrawLight(in, in, out, out)` and `IsSignalKeptLit`;
  - the `SceneState` fields and `FrameRecorder.Draws`;
  - `Log.Initialize(string)`;
  - the 4-argument `VehicleCatalog.FindFiles` and `VehicleCatalog.Load(string, VehicleLayer, out …)`.
- `BenchAccess` stays the only place where the bench touches internals by name. The bench must keep compiling against
  4a8441b and every later commit.

**Commands** (from the worktree root)
- Build the plugin: `dotnet build src/BveShadow/BveShadow.csproj -c Release`, with 0 warnings.
- Tests: `dotnet test tests/BveShadow.Tests -c Release`. All must pass; record the count.
- Tools: `dotnet build` of tools/RenderCheck, tools/RouteProfileCheck and tools/ShadowBench (0 warnings), and
  `tools/check.ps1` passes.
- Shaders: `tools/check-shaders.ps1 -Report <file>` whenever an .hlsl file changes. Keep the slot limits that exist at that
  time, including LocalLight PS ≤ 760.
- Bench: `tools/ShadowBench/ab.ps1` with the protocol of the quality plan (section 3 there).
  - Use `-Out C:/Users/user/AppData/Local/Temp/shadow-next/bench-runs/<step>-<what>`.
  - No other GPU work during timing.
  - A pair whose reference ratio is outside 0.95-1.05 is rerun.

**Never**
- Launch BVE.
- Write under G:/Documents/BveTs (read-only use is allowed: route files, station lists) or under C:/Users/Public/Documents/BveEx
  (except K2, and only under Q10).
- Write outside the worktree and C:/Users/user/AppData/Local/Temp/shadow-next.

**Extra worktrees and clones** go under C:/Users/user/AppData/Local/Temp/shadow-next/wt-<name>, and are removed with
`git worktree remove` at the end of the step.

**What "not slower" means**
- No quality level is slower than the quality branch's final tip (call it Q7) in daytime, or than c52881e at night.
- No SLOWER line in pairs.txt.
- CPU/GPU `shadowTotal` mean and p95 medians ≤ 1.00 at every level, unless a step's acceptance allows otherwise.

---

## 3. Step 1: merge the three branches

Topology: master (b83310e) is an ancestor of vehicle-lights (c52881e). So "three branches" means two lines:
- settings + lights (vehicle-lights);
- quality (Q7).

### M1. Fast-forward master, create `release-next`, merge (textual)

**Do**
1. **Pre-flight (read only).**
   - Q7 is committed, and `git -C G:/Claude/Release-202611/BveShadow-quality status --porcelain` is empty.
   - No `BveShadow.Bench` process is running.
   - Record Q7, c52881e and b83310e.
   - Check whether master or vehicle-lights is already an ancestor of Q7 (`git merge-base --is-ancestor`). If vehicle-lights
     is already in Q7, the quality workflow did B5 step 3. Then skip items 3-4 and do only M2-M3, against the parts not yet
     merged.
2. **Fast-forward master (Q1).** `git -C G:/Claude/Release-202611/BveShadow-fix merge --ff-only vehicle-lights`.
3. **Create the branch and worktree.**
   `git -C G:/Claude/Release-202611/BveShadow-fix worktree add -b release-next G:/Claude/Release-202611/BveShadow-next shadow-quality`.
   The first-parent history is then quality's, as B5 wants, and the BveShadow-quality worktree is not touched.
4. **Merge.** `git merge --no-ff master -m "統合: master (設定の hub 版 2・車両の灯火) を速さと描画距離までの影の枝に取り込む"`.
   Resolve the conflicts with the rules of `dropin-and-merge.md` B6 and the B3 table:
   - **tools/check-shaders.ps1:** quality's script plus `$slotLimits = @{ 'LocalLight.hlsl|PSMain' = 760 }`, checked for every
     variant. Keep the LocalLight slot print and its comment. The same limit goes into `check-shaders.sh`.
   - **Core/ShadowSettings.cs:** the union. Quality's presets and `QualityKeys`; lights' vehicle properties, helpers and cases.
     The far cases go next to the cascade keys.
   - **IniKeyCatalog.cs:** the union. `IniKeyCatalogHasEveryKeyOfApply` must pass.
   - **BveShadow.ini:** stage 7's text for the shadow keys, lights' headlight and vehicle lines verbatim, `IniVersion = 2`.
   - **README.md:** quality's rows for its keys, everything else from lights/master verbatim. One 未公開 section per feature:
     速さと描画距離までの影 / 車両の灯火 / 一時停止の画面 / 路線の指定. Keep the GUI試験版 note at the top.
   - **tests/LightingAndSettingsTests.cs:** replace the hand-written `BundledIniMatchesDefaults` with the reflection
     comparison (dropin A2.1).
     - Compare every public get-only property, skipping `SourceLines`, `ExplicitKeys`, `LegacyTemplateNotes` and
       `IniVersion`.
     - Keep the explicit `ExplicitKeys` asserts.
     - Add `MissingIniEqualsDefaults`.
     - Take the union of the other tests (`QualityLevelsSetPerformanceKnobs` and `DefaultsMatchMediumQuality` with quality's
       numbers).
   - **TrialSettingsTests and RuntimeOverlayTests:** the union.
   - **ShadowRenderer.cs:** keep both sides. The order in `Render` is `UpdateCabShade` → `UpdateBackgroundCue` → light
     direction → casters → … → `RenderSunProbe`, with the vehicle debug markers after the overlay. `DescribeScene` keeps
     both the far line and `DescribeBackgroundCue`.
   - **SkyCoverMap.cs / SunProbe.cs:** keep lights' `ForceUnderground || BackgroundForcesUnderground` and `BoxHeight`.
     Quality's time-based follow must also cover the forced path.
5. After each resolved file, check `git diff master -- <file>` and `git diff Q7 -- <file>`: every hunk of each side must be
   present.

**Acceptance**
- Plugin 0 warnings; all tests pass (more than 915). RenderCheck, RouteProfileCheck and ShadowBench build; `tools/check.ps1`
  passes.
- check-shaders: every program compiles, LocalLight PS ≤ 760, and the INSTANCED variants compile.
- `git log --first-parent` of release-next is Q7's history plus one merge commit.
- results.md lists every conflict and its resolution. Committed (the merge commit).

### M2. Semantic follow-ups that no conflict shows (dropin-and-merge B3, items 1-4)

**Do**
1. **「影の画質」 help** (`bveshadow.quality` in RuntimeItemCatalog): 「高いほど近くの影が細かく、小さな物まで影が付き、重くなります。どの段も描画距離まで影を出します。」.
   Fix the same text in TrialSettingsModel and docs/GUI-BETA.md if they carry it.
2. **Selective invalidation.**
   - `ApplyRuntimeChanges` (RuntimeControls.cs) passes the changed keys.
   - `Renderer.InvalidateCascadeCache` runs only when a shadow-map key changed: Resolution, Cascades and every `QualityKeys`
     key, Softness, DepthBiasTexels, NormalOffset, CasterBackDistance, CasterMaxHeight, the OwnTrain* keys, AlphaThreshold,
     CutoutShadow, CastFromTranslucent, StaticShadowCache, and every Far* key.
   - Put the key list in Core (for example `RuntimeItemCatalog.ShadowMapKeys`) with a test that every `QualityKeys` and Far*
     key is in it.
   - When it does invalidate, the far map keeps `FarStatic` on screen and rebuilds into `FarBuild` (no blank, no fade-in).
3. **「遠くの影」 row (Q2).** A choice with the steps 描画距離まで / 出さない (`FarShadow = auto` / `off`), order 125, between 120
   (後ろの建物の影も出す) and 130 (駅では影を薄くする). Update the RuntimeItemCatalogTests counts (`bveshadow` detail rows
   +1).
4. **QualityKeys.** Check that it contains `FarCacheMargin` and `ReceiverBatchDistance`, so that choosing 影の画質 at runtime
   removes their file lines in `Overlay`. Add a test.
5. **The hub group list.** Add `RuntimeItemCatalog.Groups` (id, label, order) and make `RegisterVisualToolItems` loop over
   it (dropin A5.1). Tests:
   - every item's `Group` is in `Groups`;
   - the orders lie strictly between 30 and 60 and stay in this order.

**Acceptance**
- 0 warnings; all tests pass, including the new ones.
- `grep -rn "遠くまで影" src docs README.md` finds nothing.
- Committed.

### M3. Bench runtime switch and the merge gate (dropin-and-merge B7)

**Do**
1. **Two ShadowBench options**, both reached through BenchAccess, and both no-ops with a warning on trees that lack the
   members:
   - `--time <hours>`: sets `renderer.SceneTimeHours`.
   - `--switch <frame>:<Key>=<Value>[;<Key>=<Value>…]`, repeatable. At that run frame it applies the change the same way
     `ApplyRuntimeChanges` does: `ShadowSettings.Overlay` + `Parse`, then `Settings.CopyFrom`, then the selective
     invalidation from M2.
     - If that code is not callable from the bench, first move the pure part into a Core helper that both RuntimeControls
       and the bench call.
2. **Per-frame CSV columns** (optional counters, NaN when missing): `ProbeAbove`, `Probe.AboveGround`,
   `Probe.CoveredAbove`, `UndergroundFactor`, `SceneNightFactor`, `LastSunElevation`. Step S1 uses them.
3. **Run the gate.**
   - **Day:** `ab.ps1 -Base <Q7> -Rounds 3 -Look -Motion`. Expected:
     - no SLOWER;
     - PNGs identical, or ≤ 1/255 on ≤ 0.1 % of pixels (the contrast curve);
     - identical motion and coverage numbers;
     - 0 bytes per frame;
     - the reset segment passes.
   - **Night:** the same with `-Extra '--light','0.1,0.1'`, vs Q7 and vs c52881e. Night PNGs are compared with c52881e.
   - **Runtime switch:** at medium, `--switch 300:Quality=low --switch 420:Quality=ultra --switch 540:Quality=medium --switch 660:AmbientOcclusion=0 --switch 720:AmbientOcclusion=2 --switch 780:Resolution=1024 --switch 900:Resolution=2048 --switch 1000:ColorTemperature=…`
     (a non-shadow key). Expected:
     - no exception;
     - images back to the steady state within the rebuild frames;
     - the non-shadow key causes no cascade or far rebuild;
     - 0 bytes per frame afterwards.
   - **vs the vehicle-lights tip** (`-Base c52881e`, timing only): the gains as the user will see them. Record them.
   - **Hub harness** (`shadow-next/hubcheck`, SrcRoot = release-next `src/BveShadow`): rebuild hub-new from a read-only copy
     of today's installed BveVisualTool.dll, or from the matching source if available. The rows must equal dropin A5, plus
     「遠くの影」 at order 125. Also run with `vehicle`.
   - **check-defaults** (`shadow-next/check-defaults`, SrcRoot = release-next): only `IniVersion` differs.

**Acceptance**
- All of the above hold, and the bench builds against 4a8441b, c52881e, Q7 and HEAD.
- If the night timing of any level is slower than c52881e, do M4 before continuing. Otherwise M4 is skipped and noted.
- Committed (bench changes, plus any Core helper with tests).

### M4 (only if M3's night timing fails). Lights performance

This is the first step where LocalLights.cs may change, with bit-identical night images vs the parent:
- the instanced SpotCaster depth pass, using the quality grouping and `InstanceBuffer`;
- the precomputed `IntersectsView` overload in LocalLights.

**Acceptance:** the night bench is not slower than c52881e at any level, and the PNGs are identical to the parent. Committed.

---

## 4. Step 2: the season-change darkness (sunset probe)

### S1. Do not use the shadow-map sun test when the computed sun is below 3 degrees

**Do**
1. **Apply the four changes** of `season/fix.diff` by hand, **without the two BOM lines** (the first line of SkyCoverMap.cs
   and SunProbe.hlsl must be unchanged):
   - **DayLight.cs:** `ProbeMinElevation = 3` and `SunProbeUsable(elevation)`.
   - **SkyCoverMap.cs, `GetProbeExtras`:** `SunTestOff = DayCycleActive && !DayLight.SunProbeUsable(LastSunElevation)`.
   - **SunProbe.cs:** the `ProbeExtras.SunTestOff` field, and `extras.SunTestOff ? 1 : 0` in the c14.w slot.
   - **SunProbe.hlsl:** the `g_CabParams.w > 0.5` block that sets `target = 1; nearSun = 1;`, placed after `target` is computed
     and before `target *= 1 - force;`. Also update the c14 comment.
   - After the merge, the line numbers have moved (quality stage 2 moved the readback and stage 6 made the follow
     time-based). Find the places by text, and check that `c14.w` is still unused and that the forced path still runs after
     the new block.
2. **Copy the tests.** Copy `season/repo/tests/BveShadow.Tests/SunsetProbeTests.cs` and add
   `<None Include="..\..\src\BveShadow\Shaders\SunProbe.hlsl" Link="SunProbe.hlsl" CopyToOutputDirectory="PreserveNewest" />`
   to the tests csproj, if it is not there yet. The 4 tests:
   - `UndergroundProbeUndoesTheNightLight`;
   - `ProbeIsNotTrustedBelowTheClampedSun`;
   - `ProbeUsableCoversEveryElevationWhereTheSunStillCastsShadows`;
   - `ShaderIgnoresTheShadowMapAfterSunsetButKeepsTheForcedUnderground`.
3. **One more test.** At night with `SunTestOff`, the quality night receiver skip still fires: `CoveredShadow == 0` and
   `DaylightFactor <= 0`. So the fix does not add GPU work at night.
4. **Bench evidence** (M3 options, medium):
   `--set SunSeason=summer --set DayCycle=true --time 17.5 --switch 300:SunSeason=winter --frames 900`,
   before (parent) and after.
   - Also an elevation sweep `--sun P,215` with P = 35, 10, 6, 3 and 1.5, with DayCycle off. This shows the probe is unchanged
     where the fix does not apply.
   - And a sunrise case: `--time 6.0 --set SunSeason=winter`, so the sun rises through 3° during the run.

**Acceptance**
- 0 warnings; all tests pass (+5).
- check-shaders: SunProbe compiles and its slots are ≤ the parent + 10.
- **Bench, after the switch:**
  - max `UndergroundFactor` = 0 and `Probe.AboveGround` = 1.0 in every segment;
  - before the fix (parent), max U ≥ 0.9 after the switch. This reproduces the note.
- **Sweep with DayCycle off:** bit-identical CSV probe columns vs the parent.
- **Sunrise:** no frame with U > 0.5 in the open.
- **Timing:** no SLOWER (day and night).
- results.md records the known trade-off: with SkyCover = false, no zones and night, an unmarked tunnel counts as above
  ground. The docs get it in D1.
- Committed.

---

## 5. Step 3: sun direction and the `Sun{}` syntax

The design is `sun-direction.md`; section numbers below refer to it. The steps follow its section 11, with the glue split
into two: N6 adds plumbing only, with no visible change, and N7 switches the sun over. Every step up to N6 must leave the
picture unchanged.

### N1. Sun path maths

**Do (design 4).**
- `SunPath.Compute` in atan2 form, with a wrapped hour angle (H = wrap180((solar − 12)·15)).
- `SunSeasonMath.Declination(season, latitude)`, with hemisphere mapping. At latitude 0, use the northern convention.
- The solar-time longitude difference is wrapped across ±180.
- `SunLatitude` is clamped to ±90.
- The existing callers (ShadowRenderer, `ShadowExtension.Profile.AlphaSunSin`, `MaterialAlpha.SunSin`) use the new helpers.
  TimeZoneMeridian keeps its meaning in this step.

**Tests.** `SunPathTests` and `SunSeasonMathTests` as in design 9:
- the atan2 form equals the old acos form at Tokyo for H ∈ [−179, 179] within 1e-6°;
- 24.3 h and 0.3 h give the same azimuth;
- −35° at noon in local summer gives az = 0;
- lat 80 in summer at midnight, and lat 80 in winter at noon;
- lat 90;
- the equator at the equinox, at noon (no NaN);
- Fiji and Kiribati solar time.

**Acceptance**
- 0 warnings; tests pass.
- Bench `--time 7.2` and `--time 15.0` at DayCycle on: bit-identical PNGs vs the parent at Tokyo values (no change for
  northern sites before midnight).
- results.md notes the one intended behaviour change: an ini with a negative `SunLatitude` now gets the local-summer
  declination.
- Committed.

### N2. TrackGeometry (pure)

**Do.** `Core/Sun/TrackGeometry.cs` (design 5.1):
- (location, curvature) nodes, stable-sorted, with the later node winning on equal locations;
- prefix arrays;
- exact arc positions with sinc;
- `HeadingAt` and `PositionAt` in O(log n).

**Tests** (design 9 `TrackGeometryTests`):
- a straight line;
- a full circle closes within 1e-6 m;
- the arc chord against the closed form;
- a 1 m-node clothoid against numeric integration;
- a Turn arc;
- out-of-order nodes are sorted;
- the later of two equal locations wins;
- agreement with BVE's Direction recurrence;
- a 100k-node route builds in < 50 ms in the test.

**Acceptance:** 0 warnings; tests pass; no change outside Core and tests. Committed.

### N3. Coordinates and time zone (pure)

**Do.** `Core/Sun/GeoCoordinate.cs` and `Core/Sun/UtcOffset.cs`: the grammar, errors and estimation table of design 3.

**Tests:** `GeoCoordinateTests` and `UtcOffsetTests` with every accepted form, every error message string exactly, the swap
rule, normalisation, and the estimation boxes (Tokyo, Ishigaki +9, Shanghai, Mumbai, Paris, London, Jakarta, Sydney).

**Acceptance:** 0 warnings; tests pass. Committed.

### N4. Profile syntax `Sun{}`

**Do (design 2.1-2.5).**
- **ProfileModel:** `RouteProfileFile.Suns`, `SunSpec`, `SunPointSpec`, `SunBearingSpec`.
- **ProfileCompiler:**
  - `Context.Sun` and `CompileSun`;
  - placement at the top level and inside Map, rejected elsewhere with the exact messages;
  - one Sun per place, and no name;
  - RailSim Sun keys get their own message, and the `Sun = …;` assignment form has a message;
  - the `EnvInfo` message.
- **The parser fatal-message hints:** `°`/`度`/`北緯` outside quotes, `"` inside DMS, a leading `+`. They stay fatal.
- **IniKeyCatalog:** the new kind `RouteFactSun` for SunLatitude, SunLongitude, SunNorth and TimeZoneMeridian, with the
  design's messages. Update RouteSettingsTests (the old line 366 expectation).
- **Update `RailSimWordsAreAcceptedWithWarning`** for `Sun{ Size = 1; }`.

**Tests:** ProfileCompilerTests and ProfileParserTests per design 9. RouteProfileCheck still builds and reports the new
diagnostics.

**Acceptance**
- 0 warnings; tests pass.
- `RouteProfileCheck` over every file in `samples/BveShadow.Routes` has no new warning.
- Running RouteProfileCheck (read only) over the route folders of G:/Documents/BveTs gives the same diagnostics as the parent,
  apart from the new `Sun` rule wording. Compare the outputs.
- Committed.

### N5. SunResolver, SunSite, SunInference, SunYaw (pure)

**Do (design 5.2-5.4, 6 computation, 7 types).**
- `SunResolver`: SunSpecs + TrackGeometry + StationPoints → `SunSite` + diagnostics. It does:
  - layer precedence (whole block, no merging);
  - Global and Local fit;
  - the checks (scale, outlier, mirror, segment, near points, pole);
  - Point + Bearing, and North;
  - the site along the route;
  - the time zone (written or estimated).
- `SunSite.NorthAt(L)`, `LatitudeAt`, `LongitudeAt`, `UtcOffsetHours`, `Source`, `Describe()`.
- `SunInference`: snapshot → ψ_N or a reason, with each unusable case of design 6.
- `SunYaw.Compute(source, ψ, trim, az, θ_A, legacyNorth)`: `legacy` returns exactly `legacyNorth + az`.
- `AnchorHeading.FromBaseToAnchor(θ_base, M31, M33)` and the sign self-check (design 1.1) as pure functions.

**Tests:** SunResolverTests and SunInferenceTests per design 9, including:
- ψ recovered within 0.01°;
- 100 m noise gives < 1° error on a 10 km chord;
- Sydney and Fiji;
- each warning text;
- the flipped sign detected;
- `SunYaw` legacy, and `auto` with ψ = θ_A, both reproduce the old value.

**Acceptance:** 0 warnings; tests pass; still no runtime change. Committed.

### N6. Runtime plumbing (no visible change)

**Do (design 1.1, 5.1 reading, 6 capture, 8 logging).**
- **New partial `ShadowExtension.Sun.cs`.**
  - At scenario load, read `Scenario.Map.MyTrack.Curves` through BveTypes inside try/catch. Skip the −8.99e307 seed and
    build TrackGeometry.
  - Cross-check against `StructureBlock.Direction` of the drawn blocks once per session, and log the 「線路の形: …」 line.
  - Call `SunResolver` next to `ZoneResolver`, reusing its station list. It runs even with no profile files.
- **TrackAnchor.** On an `AnchorOrientationEpoch` change and on the first frame, compute θ_A with the self-check, then
  `Recorder.AnchorHeading` and `TrainHeading`.
- **Raw light capture.** `Renderer.RawRouteLightDirection` is recorded at the top of `ApplyBlockLight` when it writes the
  route light, *before* the day cycle overwrites it. Then the inference snapshot is taken (design 6 conditions).
- **Logging.** The load-time log lines of design 8, and the new 「[太陽の向き]」 section in scene.txt next to
  「季節から求めた太陽」. The section shows the train's true track bearing.
- The renderer still uses the legacy yaw. The new values are only computed, logged and reported.

**Acceptance**
- 0 warnings; tests pass.
- Bench PNGs and motion numbers are bit-identical vs the parent (day, and DayCycle at `--time 7.2`).
- 0 bytes allocated per frame. θ_A and the site are evaluated without allocation.
- The curve read and fit cost at load is logged.
- results.md says that the IL sign and the real-route numbers can only be checked in BVE (section 9).
- Committed.

### N7. Switch the sun to the route frame

**Do (design 7).**
- **ini keys.** `SunNorthMode = auto | noinfer | ini | legacy` (default `auto`) and `SunNorthTrim` (−180…180, default 0).
  Add them to ShadowSettings, IniKeyCatalog (kind Weather) and BveShadow.ini (commented defaults with short Japanese
  comments; D1 completes the text).
- **The renderer yaw.** `yawDegrees = SunYaw.Compute(...)` replaces `Settings.SunNorth + azimuth`. Find it by text; quality
  stage 6 reworked that block.
  - solarHours comes from the site's longitude and UTC offset.
  - δ comes from `SunSeasonMath` with the site latitude.
  - When there is no stable space but `StructureView` exists, compute in the train-block frame.
  - `AlphaSunSin` / `MaterialAlpha` use the site.
- **Inference.** ψ from the N6 snapshot, computed lazily, so it also works when the season is turned on later.
- **Q3:** `LightYaw` is measured in the route frame (yaw_anchor = LightYaw − θ_A), unless the user said no.
- **Q4:** SunNorth now means the route frame. `legacy` keeps the exact old formula.
- **Q5:** per-scenario inference, with no cache file.
- **The hub row.** A number row 「北の向きの補正」 (`SunNorthTrim`) on `numbers:bveshadow` via RuntimeItemCatalog. Its help names
  the active source (路線の指定 / 推定 / ini / 従来), which is fixed for the session.
  - TrialSettingsModel: 「北の向き」 → 「北の向きの補正」 on `SunNorthTrim`.
  - `SunNorthTrim` is not a shadow-map key. A change moves the light, and the existing light-tolerance path rebuilds the
    maps.
- **Smooth north along the route.** With `Fit = Local`, ψ_N(L) changes slowly while the train runs. That change goes through
  the same no-latch light path as the DayCycle sun (quality stage 6).
  - Add a test that the yaw change per metre is bounded by the knot slopes.
  - Add a bench run with a synthetic north drift of 3°/10 km at 25 m/s. Its far-map and cascade rebuild counts must stay
    ≤ the `--time` DayCycle run's.

**Tests**
- `SunNorthMode = legacy` gives exactly the old yaw on the renderer helper.
- `auto` without a site falls back per design 6.
- Settings parse and clamp, and `BundledIniMatchesDefaults` (the reflection form) covers the new keys.
- RuntimeItemCatalogTests counts.

**Acceptance**
- 0 warnings; tests pass.
- **Bench:** the bench has no MyTrack, so the source is ini or legacy. With `--set SunNorthMode=legacy`, PNGs are
  bit-identical to the parent. With the default, the difference is explained in results.md: ini north in the route frame
  equals the old value when θ_A = 0, which is the bench's case.
- Timing: no SLOWER.
- The hub harness shows the new row.
- check-defaults: only `IniVersion` differs.
- Committed.

### N8. Samples

**Do (design 10, Q7, Q8).**
- **Check the coordinates.** Check each sample coordinate against a public source (GSI 地理院地図, or the operator's or
  Wikipedia station coordinates; read only). Write the source and date in each file header.
- **Active and template files.**
  - Routes whose points are all checked to ≤ 150 m become active `Sun{}` blocks: KTKH (inside the existing
    `KTKH_浅草線.txt`), 東海道 70s, 阪和/関空, 中央西線, 有楽町線, りんかい線, 阪急神戸, 副都心線.
  - The rest become commented templates: 南海高野, 京成, 西武池袋, 武蔵野・京葉, 東京モノレール, 東上, 新京成.
  - Yellow Line is active for the site only.
- **Station names.** Check them again against each route's station list with StationMatcher folding (read only, from
  G:/Documents/BveTs).
- **Samples test.** Every file in `samples/BveShadow.Routes` compiles with no warning, and every active Sun has ≥ 2 usable
  points or Point + Bearing.

**Acceptance**
- 0 warnings; tests pass.
- Offline resolver run (a test or a RouteProfileCheck extension, read-only maps): for each active sample, report the fit
  ψ_N, the scale (0.9-1.1) and the largest residual (< 300 m) in results.md. A sample that fails becomes a template.
- Committed.

---

## 6. Step 4: single-DLL drop-in

The design is `dropin-and-merge.md` part A. A2.1 (the reflection test) and A5.1 (`Groups`) were already done in M1 and M2.

### P1. Running without an ini

**Do (A2.2-A2.3).**
- `RuntimeItemCatalog.ResetLabel(bool hasIni)` and `ResetHelp(bool hasIni)`: 「初期値に戻す」, and
  「BveShadow.ini が無いので、初期値に戻します。前照灯と灯りの項目も戻ります。」 when there is no ini.
- `RegisterVisualToolItems` picks the text once.
- The load line 「設定ファイル (BveShadow.ini) が無いので、初期値で動きます。」.

**Tests:** the label and help for both cases; `MissingIniEqualsDefaults` (from M1) still passes with N7's keys.

**Acceptance:** 0 warnings; tests pass; check-defaults reports only `IniVersion`. Committed.

### P2. Built-in vehicle-light presets

**Do (A3).**
- Add `<EmbeddedResource Include="..\..\samples\BveShadow.Vehicles\Presets\*.txt" LogicalName="BveShadow.Vehicles.Presets.%(Filename)%(Extension)" />`
  to the plugin, RouteProfileCheck and test csprojs.
- New `Core/Vehicles/BuiltInPresets.cs`, and `VehicleFileRef.BuiltIn`.
- New `VehicleCatalog.FindFiles(…, builtIns)` and `Load(ref, out …)`. The existing signatures stay.
- The V0 merge by file name: a disk file replaces the built-in one, and an empty or BOM-only file switches it off. Both cases
  get notes.
- The built-in path is `Path.Combine(ext, "BveShadow.Vehicles", "Presets", name)`, with no `<>` characters.
- Compiled built-ins are cached by name and SHA-256.
- Callers: `ShadowExtension.Vehicle.cs` (`BuildVehicleSession`) and `tools/RouteProfileCheck/VehicleChecker.cs`.
- The log suffix 「 (BveShadow.dll に同梱)」.
- `tools/package.ps1` no longer creates an active `BveShadow.Vehicles\Presets\`. The copies go to
  `samples\BveShadow.Vehicles\Presets\`.
- Change the preset headers to explain "inside the DLL; a same-named copy overrides it; an empty file switches it off".

**Tests:** A3 tests 1-9.

**Acceptance**
- 0 warnings; tests pass.
- `RouteProfileCheck --extension <empty folder in shadow-next>` finds both built-ins.
- The hub harness with `vehicle` shows `bveshadow.vehicle` / `bveshadow.marker` for a C-ATS identity, with no preset files
  on disk.
- Committed.

### P3. Write no file unless the user asks

**Do (A4).**
- **The log modes.**
  - New `Core/LogBuffer.cs`: the first 400 lines plus a ring of the last 4,000, guarded by a lock.
  - New `Log.Initialize(string directory, bool toFile)`. `Log.Initialize(string)` stays and means file mode.
  - The ShadowExtension constructor checks `File.Exists(<ext>\BveShadow.ini)` first. The constructor order follows B6.
- **The 「ログを保存」 action.**
  - Id `bveshadow.savelog`, group `bveshadow`, level 1, order 910.
  - `SetCondition(…, () => Log.InMemory, "", hide: true)`.
  - The help is 「BveShadow.log を BveShadow.dll と同じフォルダーに書き、このあとの記録も書き足します。」.
  - `RegisterVisualToolItem` dispatches actions by id.
- **The other triggers.** The same button in TrialSettingsForm, and a diagnostics request (`capture.request` or
  `AutoCapture`), switch to file mode. Saving rotates `BveShadow.previous.log` as today.
- **Errors in memory mode.** BveShadow stops drawing as today, keeps the exception in the buffer, and writes nothing.

**Tests**
- LogBuffer: bounds, order, the head kept, the ring wrap, thread safety (2 writers), and flush to a temp folder with
  rotation.
- RuntimeItemCatalogTests (the action and its condition).
- A source or reflection test that no other write site runs by default: the A4 table's opt-in keys are all off in `Default`.

**Acceptance**
- 0 warnings; tests pass.
- **Offline drop-in check.** A test or small tool loads the plugin's Core with an empty temp `<ext>` folder, runs settings,
  rules, the vehicle catalog and the log through a simulated session start, and lists the folder: it stays empty until
  `SaveLog` is called.
- The hub harness shows 「ログを保存」 after `reset`. The bench and RenderCheck still write their logs.
- Committed.

---

## 7. Step 5: documentation

### D1. README.md, BveShadow.ini, docs/GUI-BETA.md

**Do**
- **README 導入.**
  - 「BveShadow.dll だけを `BveEx\2.0\Extensions` に置いても動きます」: the defaults equal the shipped ini.
  - The log rule: 「BveShadow.dll だけを置いたときはログを書きません。不具合を知らせるときは一時停止の画面の『ログを保存』を使うか、空の BveShadow.ini を置いてください。」.
  - The full install writes the log.
- **README 設定.** Rows for `SunNorthMode`, `SunNorthTrim`, the new meaning of `SunNorth` (路線の初めの直線の向きから測る)
  and `SunLatitude` ±90, and the 「遠くの影」 row.
- **README 路線の指定.** A short `Sun{}` section that points to author-syntax.md.
- **README 車両の灯火の指定.** The built-in presets and the override / switch-off rule.
- **README 制限.**
  - With SkyCover = false, no zones and night, an unmarked tunnel counts as above ground.
  - Summer time is not modelled.
  - The equation of time is ignored.
  - Inferred north depends on the scenario's start point.
- **README 症状ごとの調整.**
  - 「夕方に季節を変えると昼の明るさに戻る」 is fixed (no setting needed).
  - 「影の向きが地図と合わない」 → `Sun{}`, `SunNorthTrim`, and the scene.txt 太陽の向き section.
- **README 更新の記録.** One 未公開 section per feature: 速さと描画距離までの影, 車両の灯火, 一時停止の画面, 路線の指定, 夕方の暗さ,
  太陽の向き, DLL だけで動く.
  - Keep the note that frame intervals of about 16.7 ms at 60 Hz are not a slowdown.
- **BveShadow.ini.**
  - Header: 「このファイルが無くても同じ値で動きます」.
  - Full Japanese comments for `SunNorthMode`, `SunNorthTrim`, `SunNorth` (route frame; old meaning via legacy) and
    `SunLatitude`.
  - `IniVersion = 2` unchanged, and say why no remap is needed.
- **docs/GUI-BETA.md:** 「遠くの影」, 「北の向きの補正」, 「ログを保存」, 「初期値に戻す」, and the 影の画質 text.

**Acceptance**
- 0 warnings; tests pass (BundledIniMatchesDefaults, and the README-reading tests if any).
- Every key in IniKeyCatalog of kind Weather/Heavy added in this release appears in README and BveShadow.ini.
- `grep` finds none of the stale strings: 「遠くまで影」, 「Presets フォルダーを消すと」 (or whatever the old preset header said),
  「走り始めの線路の向き」 (except under legacy), and the quality plan's stage-7 list.
- No .cs/.hlsl behaviour change. Committed.

### D2. author-syntax.md, vehicle-syntax.md, VALIDATION.md, PROVENANCE

**Do**
- **docs/author-syntax.md:** a new chapter 「太陽の向き (Sun)」 (design 10 end). It covers:
  - keys, coordinate forms and accuracy;
  - Bearing as 距離程が増える向き;
  - precedence;
  - inference and its limits;
  - the scene.txt check;
  - a southern-hemisphere example.

  Update the table at the old line ~780 (路線の事実 v1 未対応) and the `EnvInfo` row (~802).
- **docs/vehicle-syntax.md:** the V0 row (built-in), and appendix C.
- **docs/VALIDATION.md:** add the final per-level table (4a8441b vs c52881e vs HEAD, day and night) from results.md, the
  sunset-probe bench case, the runtime-switch segment, and how to run hubcheck and check-defaults.
- **docs/PROVENANCE.md:** the sources of the sample coordinates (N8).

**Acceptance**
- Every example block in author-syntax.md's Sun chapter compiles with the expected diagnostics, through a test that extracts
  them, like the vehicle-syntax samples test if one exists. Otherwise copy the blocks into a test.
- Committed.

---

## 8. Step 6: package and install for the user's BVE check

### K1. Release gate and package

**Do**
1. **Version (Q9).** Set `<Version>` in BveShadow.csproj and commit.
2. **Full gate on HEAD:**
   - build, tests, tools and `tools/check.ps1`;
   - check-shaders with the report;
   - bench `ab.ps1 -Base 4a8441b -Rounds 3 -Look -Motion` (day), the night pair vs c52881e, the runtime-switch segment, the
     sunset case, `--draw 800` and `--size 1920x1080` at medium;
   - hubcheck (no ini, vehicle, nogroup) against a read-only copy of today's installed BveVisualTool.dll;
   - check-defaults;
   - RouteProfileCheck over the user's routes (read only), with no new Fatal.
3. **Fast-forward master** (in BveShadow-fix): `git merge --ff-only release-next`. Record the tip.
4. **Package.** `tools/package.ps1 -OutputDirectory C:/Users/user/AppData/Local/Temp/shadow-next/dist/<version>` (an empty
   folder, a clean tree, the committed version).
   - Check that the zip has no active `BveShadow.Vehicles\Presets\`.
   - Check that SHA256SUMS.txt matches.
   - Check that BveShadow.dll contains the resources `BveShadow.Vehicles.Presets.*` and `BveShadow.Shaders.*` (a reflection
     load in a small check).
5. **Write two scripts** to `dist/<version>/` (UTF-8 with BOM, PowerShell 5.1), and do not run them:
   - **`install.ps1 -Mode Full|DllOnly [-Ini <path>]`.** It:
     - refuses if `BveTs.exe` is running;
     - backs up every BveShadow* file and folder in `C:\Users\Public\Documents\BveEx\2.0\Extensions` (and
       `LoadedExtensions.xml`) to `C:\Users\Public\Documents\BveEx\2.0\_Release202611Backup\<yyyyMMdd-HHmm>-next\`;
     - copies BveShadow.dll to `Extensions\BveShadow.dll`. That matches LoadedExtensions.xml's `Path="BveShadow.dll"`,
       so it does not edit that file.
     - With `Full`, it also copies BveShadow.ini (or the file given with `-Ini`, for example the backed-up
       `_Release202611Backup\20261101-1200\BveShadow.ini`), BveShadow.rules.txt and README.md.
     - It prints what it did.
   - **`restore.ps1 <backup folder>`:** puts the backed-up state back, and removes files that install.ps1 added and that did
     not exist before.
   - Add a test for the scripts on a fake Extensions folder under shadow-next (both modes, then restore = the original
     listing).

**Acceptance**
- The whole gate passes: no SLOWER vs 4a8441b at any level by day, and none vs c52881e at night.
- master == release-next.
- The zip and the scripts exist, and the script test passes.
- results.md has the final summary: user-facing numbers, the commit list, and the open items that can only be checked in BVE.
- Committed (version bump and scripts, if the scripts live in the repo's tools/; otherwise only in dist).

### K2. Install (only with the user's permission, Q10)

- **Default:** do not install. Give the user the exact commands:
  1. `powershell -NoProfile -ExecutionPolicy Bypass -File …\dist\<version>\install.ps1 -Mode Full -Ini C:\Users\Public\Documents\BveEx\2.0\_Release202611Backup\20261101-1200\BveShadow.ini`
     for the comparison with the previous state;
  2. later, `-Mode DllOnly` for the drop-in check (after `restore.ps1`, or into a cleaned Extensions folder).
- **If the user explicitly allows it in chat,** the agent runs the same command, then lists the folder and reports the backup
  path. It never launches BVE.
- **To activate KTKH's `Sun{}`** (Q8): copy `samples\BveShadow.Routes\KTKH_浅草線.txt` from the zip to
  `Extensions\BveShadow.Routes\`. This is a step for the user; it is not part of the DLL-only check.

---

## 9. BVE で確かめてほしいこと (最後にまとめて)

エージェントは BVE を起動していません。以下は BVE でしか確かめられないことです。BveShadow.log と、必要なら
`capture.request` で取った diagnostics の scene.txt を見ながら確かめてください。

**A. 入れ方 (Full、前回の BveShadow.ini を使う)**
1. 起動してシナリオを読み込める。BveShadow.log に例外が無い。
2. 一時停止の画面と TS HUD で、「影と光」「前照灯と灯り」が「モーションブラー」と「音量」の間にある。
3. 「影の画質」の説明に「遠くまで」と書かれていない。「遠くの影」(描画距離まで / 出さない) が「後ろの建物の影も出す」の次にある。

**B. 速さと遠くの影 (いつもの路線・いつもの画質)**
1. BveShadow.log の CPU と GPU の時間が前より短い。記録 = 前処理 + 読み戻し + フック と出ている。16.7 ms を超えるフレームが減っている。
   フレームの間隔が 60 Hz で約 16.7 ms と出るのは遅くなったのではありません。
2. 画質 low・描画距離 1000 m でも、遠くの建物の影と日の当たらない面が霧のところまで暗い。
3. 近づく建物に影が急に付かない。カーブや 50〜60 m あたりで影がにじみ動かない。4 km ごとに影が跳ねない。
4. 一時停止の画面で色温度などを ←→ で動かしても、遠くの影が消えたり、もう一度ふわっと出たりしない。
5. 画面の左端と下端で影や灯りが 1〜2 フレームちらつかない。

**C. 夕方の季節の切り替え (今回の不具合)**
1. 時刻の変化を入れ、季節を選び、夕方 (例: 17:30) で夏 → 冬に切り替える。暗くなったまま戻らない (約 1 秒後に昼の明るさに戻らない)。
2. 開けた所の scene.txt に「地上らしさ 1.00」と、地下の度合い U 0.000 が出ている。
3. 夜に長いトンネルへ入ると、約 40 m で覆いの判定 (SkyCover) のログが出て U が 1 になり、トンネルの灯りが点く。
4. 日の出の前後 (例: 冬の 6:00 から走る) でも、開けた所で昼の明るさに跳ねない。

**D. 太陽の向き**
1. BveShadow.log に「線路の向きの符号が想定と逆でした」が出ない (出たら知らせてください。逆として動いています)。
2. scene.txt の [太陽の向き] で、まっすぐな所の「真北から ○ 度」が地図の線路の向きとだいたい合う (数度以内)。
3. KTKH の Sun を入れたとき (KTKH_浅草線.txt を `Extensions\BveShadow.Routes\` に写す): 駅へジャンプしても影の向きが実際の向きのまま変わらない。
   scene.txt に使った点とずれ (数十〜百数十 m) が出ている。
4. iz_hanwa (阪和線) のシナリオで、Sun を入れていないときにログに「路線の光 (Light.Direction) から推定しました」と出て、北の向きがもっともらしい。
5. 「北の向きの補正」を動かすと影の向きが回り、説明に出どころ (路線の指定 / 推定 / ini / 従来) が書いてある。
6. `SunNorthMode = legacy` にすると、前と同じ影の向きに戻る。

**E. 車両の灯火 (夜かトンネル、C-ATS か keisei.dll の車両)**
1. 前照灯のハイ・ローが車両のプラグインに合う。運転台のパネルのビームの絵が隠れる。
2. 前照灯と灯りの見え方が vehicle-lights の版と同じ。フレームレートが統合の前より下がっていない。
3. ログの「車両の指定: ファイル [V0] …」に「(BveShadow.dll に同梱)」と出る。

**F. DLL だけ (`install.ps1 -Mode DllOnly`。Extensions に BveShadow.dll だけを置く)**
1. 影が出て、一時停止の画面の行が A と同じ場所にある。「設定ファイルの値に戻す」の代わりに「初期値に戻す」と出る。
2. C-ATS の車両で前照灯の状態が合い、「車両の灯火の指定」の行が出る (同梱のプリセット)。
3. 走ったあとも Extensions に BveShadow のファイル (ログ・diagnostics など) が増えていない。
4. 「ログを保存」を押すと BveShadow.log ができ、そのあとの記録も書き足される。押したあとはその行が消える。
5. 確かめ終わったら `restore.ps1` で前の状態に戻せる。

---

## 10. Step list at a glance

| Step | What | Visible change | Gate |
|---|---|---|---|
| M1 | ff master; worktree `release-next` from Q7; merge master with conflict rules | none intended | build, tests, tools, shaders |
| M2 | 影の画質 text, selective invalidation, 「遠くの影」 row, QualityKeys, `Groups` | pause screen only | tests, grep |
| M3 | bench `--time`/`--switch`, probe columns; day/night/switch gate, hubcheck, check-defaults | none | bench |
| M4 | (only if night is slower) lights performance | none | night bench |
| S1 | sunset probe fix + 5 tests + bench evidence | the bug is fixed | bench U = 0 |
| N1-N5 | sun maths, track geometry, coordinates, `Sun{}` syntax, resolver/inference (pure) | none | tests, PNGs identical |
| N6 | track read, θ_A + self-check, raw-light capture, logs, scene.txt | none | PNGs identical, 0 alloc |
| N7 | route-frame sun, SunNorthMode/Trim, LightYaw, hub row | yes (the goal) | legacy identical, rebuild rate |
| N8 | checked samples, templates | none (samples) | fit report |
| P1-P3 | no-ini labels, built-in presets, in-memory log + 「ログを保存」 | DLL-only behaviour | offline drop-in check, hubcheck |
| D1-D2 | README, ini, GUI-BETA, author/vehicle syntax, VALIDATION, PROVENANCE | none | grep, sample-compile test |
| K1 | version, full gate, ff master, package, install/restore scripts | – | all |
| K2 | install only with the user's permission | – | user's BVE check (section 9) |
