試験用の自作の .x です。BVE では読みません。材質の並び (MeshMaterialList の中の順) とテクスチャの名前だけを確かめます。

inline_and_reference.x (UTF-8、LF)
  template の宣言と、トップレベルの名前付きの Material (LampMaterial) を含みます。
  材質の並び (ファイルの順、Mesh をまたいで通し番号):
    0  ton_3.dds       Diffuse 0.8, 0.7, 0.6, 1  Power 5  Specular 0.1, 0.2, 0.3
    1  (テクスチャ無し) Diffuse 0.5, 0.5, 0.5, 1  Emissive 1, 1, 1
    2  light.dds       {LampMaterial} の参照
    3  lamp/light.dds  Diffuse のアルファ 0.5
    4  light.dds       { LampMaterial } の参照 (括弧の内側に空白)

cp932_texture.x (Shift_JIS、CRLF)
    0  壁.bmp
    1  照明.dds

binary_header.x
  先頭が "xof 0303bin 0032" のバイナリ形式です。テクスチャの名前を読めない (理由を返す) ことを確かめます。
