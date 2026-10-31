#!/bin/sh
# シェーダーを BVE を起動せずにコンパイルして、文法の誤りをその場で見つけます。
# Windows SDK の fxc.exe を使います。実行時と同じ 4 通りの組み合わせを試します。
set -e
FXC=$(ls "/c/Program Files (x86)/Windows Kits/10/bin/"*/x64/fxc.exe 2>/dev/null | tail -1)
if [ -z "$FXC" ]; then echo "fxc.exe が見つかりません。Windows SDK をインストールしてください。"; exit 1; fi
DIR=$(dirname "$0")/../src/BveShadow/Shaders
OUT=$(mktemp -d)
STATUS=0
for f in "$DIR"/ShadowCaster.hlsl "$DIR"/GlassCaster.hlsl "$DIR"/ShadowReceiver.hlsl "$DIR"/AoDepth.hlsl "$DIR"/AoUnlit.hlsl "$DIR"/LocalLight.hlsl "$DIR"/SpotCaster.hlsl "$DIR"/FakeShadow.hlsl; do
  for v in 0 1 2 3; do
    DEFS=""
    [ $((v & 1)) -ne 0 ] && DEFS="$DEFS -DHAS_NORMAL=1"
    [ $((v & 2)) -ne 0 ] && DEFS="$DEFS -DHAS_UV=1"
    for e in VSMain:vs_3_0 PSMain:ps_3_0; do
      ENTRY=${e%%:*}; PROFILE=${e##*:}
      if ! "$FXC" -nologo -T "$PROFILE" -E "$ENTRY" $DEFS -Fo "$OUT/o.bin" "$f" > "$OUT/log.txt" 2>&1; then
        echo "NG: $(basename "$f") $ENTRY ($PROFILE) variant=$v"; cat "$OUT/log.txt"; STATUS=1
      fi
    done
  done
done
"$FXC" -nologo -T ps_2_0 -E PSMain -Fo "$OUT/o.bin" "$DIR/ShadowOverlay.hlsl" > "$OUT/log.txt" 2>&1 || { echo "NG: ShadowOverlay.hlsl"; cat "$OUT/log.txt"; STATUS=1; }
"$FXC" -nologo -T ps_2_0 -E PSMain -Fo "$OUT/o.bin" "$DIR/LightComposite.hlsl" > "$OUT/log.txt" 2>&1 || { echo "NG: LightComposite.hlsl"; cat "$OUT/log.txt"; STATUS=1; }
"$FXC" -nologo -T ps_2_0 -E PSMain -Fo "$OUT/o.bin" "$DIR/ShadowComposite.hlsl" > "$OUT/log.txt" 2>&1 || { echo "NG: ShadowComposite.hlsl"; cat "$OUT/log.txt"; STATUS=1; }
for f in AmbientOcclusion AoBlur SunProbe ColorGrade Bloom SkyTint; do
  "$FXC" -nologo -T ps_3_0 -E PSMain -Fo "$OUT/o.bin" "$DIR/$f.hlsl" > "$OUT/log.txt" 2>&1 || { echo "NG: $f.hlsl"; cat "$OUT/log.txt"; STATUS=1; }
done
rm -rf "$OUT"
[ $STATUS -eq 0 ] && echo "シェーダーのコンパイル確認: すべて成功"
exit $STATUS
