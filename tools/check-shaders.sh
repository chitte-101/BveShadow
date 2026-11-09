#!/bin/sh
# シェーダーを BVE を起動せずにコンパイルして、文法の誤りと命令の枠の数を確かめます (Git Bash などで動かします)。
# Windows SDK の fxc.exe を使います。どのファイルをどのプロファイルでコンパイルするかは、本体の呼び出し
# (ShaderSet.Compile と ShaderSet.CompilePixelShader) から読み取ります (check-shaders.ps1 と同じ決まりです)。
#   ShaderSet.Compile の物: 頂点・ピクセルシェーダーの組を変種の数だけ (bit0 = HAS_NORMAL、bit1 = HAS_UV、BVESHADOW = 1)。
#   CompilePixelShader の物: ピクセルシェーダーだけを、定義なしで、呼び出しに書いたプロファイル (無ければ既定) で。
#   ShaderSet.Compile の物でソースに INSTANCED があるもの: インスタンスで描く頂点シェーダー (ShaderSet.Instanced の bit、INSTANCED = 1) も変種の数だけ
#   (ピクセルシェーダーは変種 0〜3 の物をそのまま使います)。
#   呼び出しに定義の名前 (ShaderSet.Compile の 3 番目、CompilePixelShader の 4 番目の引数の文字列) があれば、その名前 = 1 も足します。
#   同じファイルを定義ありと定義なしの両方で呼んでいれば、両方を確かめます。
# Shaders フォルダーのどのファイルも、どちらかで呼ばれていなければ失敗にします。
# 使い方: sh tools/check-shaders.sh [-Report <命令の枠の表を書く Markdown ファイル>]
set -e
REPORT=""
while [ $# -gt 0 ]; do
  case "$1" in
    -Report|--report) REPORT="$2"; shift 2 ;;
    *) echo "分からない引数です: $1"; exit 2 ;;
  esac
done
FXC=$(ls "/c/Program Files (x86)/Windows Kits/10/bin/"*/x64/fxc.exe 2>/dev/null | tail -1)
if [ -z "$FXC" ]; then echo "fxc.exe が見つかりません。Windows SDK をインストールしてください。"; exit 1; fi
ROOT=$(cd "$(dirname "$0")/.." && pwd)
SRC="$ROOT/src/BveShadow"
DIR="$SRC/Shaders"
SET="$SRC/Rendering/ShaderSet.cs"

VS_PROFILE=$(grep -oE '"VSMain", *"vs_[0-9]_[0-9]"' "$SET" | head -1 | grep -oE 'vs_[0-9]_[0-9]')
PS_PROFILE=$(grep -oE '"PSMain", *"ps_[0-9]_[0-9]"' "$SET" | head -1 | grep -oE 'ps_[0-9]_[0-9]')
DEFAULT_PS=$(grep -oE 'string profile *= *"ps_[0-9]_[0-9]"' "$SET" | head -1 | grep -oE 'ps_[0-9]_[0-9]')
VARIANTS=$(grep -oE 'new VertexShader\[[0-9]+\]' "$SET" | head -1 | grep -oE '[0-9]+')
INSTANCED_BIT=$(grep -oE 'const int Instanced *= *[0-9]+' "$SET" | head -1 | grep -oE '[0-9]+$')
if [ -z "$VS_PROFILE" ] || [ -z "$PS_PROFILE" ] || [ -z "$DEFAULT_PS" ] || [ -z "$VARIANTS" ] || [ -z "$INSTANCED_BIT" ]; then
  echo "ShaderSet.cs からプロファイルと変種の数を読み取れません。"; exit 1
fi

OUT=$(mktemp -d)
trap 'rm -rf "$OUT"' EXIT
# 1 行に 1 つ: 「ファイル 入口 プロファイル 変種 定義(,区切り)」
LIST="$OUT/programs.txt"
: > "$LIST"
# 1 行に 1 つ「ファイル 定義の名前 (無ければ -)」です。
grep -rhoE --include=*.cs 'ShaderSet\.Compile\([^,()]+, *"[A-Za-z0-9_]+\.hlsl" *(, *"[A-Za-z0-9_]+" *)?\)' "$SRC" \
  | sed -E 's/.*"([A-Za-z0-9_]+\.hlsl)" *(, *"([A-Za-z0-9_]+)")? *\)$/\1 \3/' \
  | awk '{ if ($2 == "") $2 = "-"; print $1, $2 }' | awk '!seen[$0]++' > "$OUT/sets.txt"
while read -r f extra; do
  EXTRA=""
  [ "$extra" != "-" ] && EXTRA="${extra}=1,"
  v=0
  while [ $v -lt "$VARIANTS" ]; do
    DEFS="$EXTRA"
    [ $((v & 1)) -ne 0 ] && DEFS="${DEFS}HAS_NORMAL=1,"
    [ $((v & 2)) -ne 0 ] && DEFS="${DEFS}HAS_UV=1,"
    DEFS="${DEFS}BVESHADOW=1"
    echo "$f VSMain $VS_PROFILE $v $DEFS" >> "$LIST"
    echo "$f PSMain $PS_PROFILE $v $DEFS" >> "$LIST"
    v=$((v + 1))
  done
  if grep -qw 'INSTANCED' "$DIR/$f" 2>/dev/null; then
    v=0
    while [ $v -lt "$VARIANTS" ]; do
      DEFS="$EXTRA"
      [ $((v & 1)) -ne 0 ] && DEFS="${DEFS}HAS_NORMAL=1,"
      [ $((v & 2)) -ne 0 ] && DEFS="${DEFS}HAS_UV=1,"
      DEFS="${DEFS}INSTANCED=1,BVESHADOW=1"
      echo "$f VSMain $VS_PROFILE $((v | INSTANCED_BIT)) $DEFS" >> "$LIST"
      v=$((v + 1))
    done
  fi
done < "$OUT/sets.txt"
grep -rhoE --include=*.cs 'ShaderSet\.CompilePixelShader\([^,()]+, *"[A-Za-z0-9_]+\.hlsl" *(, *"ps_[0-9]_[0-9]" *)?(, *"[A-Za-z0-9_]+" *)?\)' "$SRC" \
  | sed -E 's/.*"([A-Za-z0-9_]+\.hlsl)" *(, *"(ps_[0-9]_[0-9])")? *(, *"([A-Za-z0-9_]+)")? *\)$/\1 \3 \5/' \
  | while read -r f p extra; do
      [ -z "$p" ] && p="$DEFAULT_PS"
      d="-"
      [ -n "$extra" ] && d="${extra}=1"
      echo "$f PSMain $p - $d"
    done | awk '!seen[$0]++' >> "$LIST"

# Shaders フォルダーのファイルと、呼び出しの名前が合うかを確かめます。
STATUS=0
for path in "$DIR"/*.hlsl; do
  name=$(basename "$path")
  if ! awk -v n="$name" '$1 == n { found = 1 } END { exit !found }' "$LIST"; then
    echo "NG: $name は本体のどこからもコンパイルされません。"; STATUS=1
  fi
done
for name in $(awk '{ print $1 }' "$LIST" | sort -u); do
  [ -f "$DIR/$name" ] || { echo "NG: 呼び出しにある $name が Shaders フォルダーにありません。"; STATUS=1; }
done

TABLE="$OUT/table.md"
: > "$TABLE"
COUNT=0
while read -r f e p v d; do
  set --
  if [ "$d" != "-" ]; then
    OLDIFS=$IFS; IFS=,
    for def in $d; do set -- "$@" "-D$def"; done
    IFS=$OLDIFS
  fi
  rm -f "$OUT/o.asm"
  if ! "$FXC" -nologo -O3 -T "$p" -E "$e" "$@" -Fo "$OUT/o.bin" -Fc "$OUT/o.asm" "$DIR/$f" < /dev/null > "$OUT/log.txt" 2>&1; then
    echo "NG: $f $e ($p) variant=$v"; cat "$OUT/log.txt"; STATUS=1; continue
  fi
  LINE=$(grep -oE 'approximately [0-9]+ instruction slots? used( \([0-9]+ texture, [0-9]+ arithmetic\))?' "$OUT/o.asm" | tail -1)
  SLOTS=$(echo "$LINE" | sed -E 's/approximately ([0-9]+).*/\1/')
  TEX=$(echo "$LINE" | sed -nE 's/.*\(([0-9]+) texture, ([0-9]+) arithmetic\)/\1/p')
  ALU=$(echo "$LINE" | sed -nE 's/.*\(([0-9]+) texture, ([0-9]+) arithmetic\)/\2/p')
  DETAIL=""
  [ -n "$TEX" ] && DETAIL=" ($TEX texture, $ALU arithmetic)"
  printf '%-22s %-6s %-6s variant %-2s %5s slots%s\n' "$f" "$e" "$p" "$v" "$SLOTS" "$DETAIL"
  # プログラムごとの命令枠の上限です (check-shaders.ps1 の $slotLimits と同じ)。局所光 (LocalLight) の PS は 760 枠までです (車両の仕様 10.5)。
  LIMIT=""
  [ "$f|$e" = "LocalLight.hlsl|PSMain" ] && LIMIT=760
  if [ -n "$LIMIT" ]; then
    if [ -z "$SLOTS" ]; then
      echo "NG: $f $e variant=$v の命令枠が読めません。"; STATUS=1
    elif [ "$SLOTS" -gt "$LIMIT" ]; then
      echo "NG: $f $e variant=$v は $SLOTS 枠です (上限 $LIMIT)。"; STATUS=1
    fi
  fi
  DTEXT=$(echo "$d" | tr ',' ' ')
  echo "| $f | $e | $p | $v | $DTEXT | $SLOTS | $TEX | $ALU |" >> "$TABLE"
  COUNT=$((COUNT + 1))
done < "$LIST"

if [ -n "$REPORT" ]; then
  {
    echo "# シェーダーの命令の枠 (fxc /O3)"
    echo ""
    echo "fxc: $FXC"
    echo ""
    echo "| ファイル | 入口 | プロファイル | 変種 | 定義 | 枠 | テクスチャ | 演算 |"
    echo "| --- | --- | --- | --- | --- | ---: | ---: | ---: |"
    cat "$TABLE"
  } > "$REPORT"
  echo "命令の枠の表: $REPORT"
fi
[ $STATUS -eq 0 ] && echo "シェーダーのコンパイル確認: $COUNT 個のプログラムがすべて成功"
exit $STATUS
