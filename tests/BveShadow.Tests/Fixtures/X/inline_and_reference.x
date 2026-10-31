xof 0303txt 0032
// 試験用の自作の .x です (BVE では読みません)。材質の並びとテクスチャの名前だけを確かめます。
template Vector {
 <3d82ab5e-62da-11cf-ab39-0020af71e433>
 FLOAT x;
 FLOAT y;
 FLOAT z;
}

template Material {
 <3d82ab4d-62da-11cf-ab39-0020af71e433>
 ColorRGBA faceColor;
 FLOAT power;
 ColorRGB specularColor;
 ColorRGB emissiveColor;
 [...]
}

template MeshMaterialList {
 <f6f23f42-7686-11cf-8f52-0040333594a3>
 DWORD nMaterials;
 DWORD nFaceIndexes;
 array DWORD faceIndexes[nFaceIndexes];
 [Material <3d82ab4d-62da-11cf-ab39-0020af71e433>]
}

template TextureFilename {
 <a42790e1-7810-11cf-8f52-0040333594a3>
 STRING filename;
}

# トップレベルの名前付きの材質です。これだけでは数えず、下の Mesh から参照したときに数えます。
Material LampMaterial {
 1.000000;1.000000;1.000000;1.000000;;
 0.000000;
 0.000000;0.000000;0.000000;;
 0.000000;0.000000;0.000000;;

 TextureFilename {
  "light.dds";
 }
}

Mesh Wall {
 3;
 0.000000;0.000000;0.000000;,
 1.000000;0.000000;0.000000;,
 0.000000;1.000000;0.000000;;
 3;
 3;0,1,2;,
 3;0,2,1;,
 3;1,2,0;;

 MeshMaterialList {
  3;
  3;
  0,
  1,
  2;

  Material {
   0.800000;0.700000;0.600000;1.000000;;
   5.000000;
   0.100000;0.200000;0.300000;;
   0.000000;0.000000;0.000000;;

   TextureFilename {
    "ton_3.dds";
   }
  }

  Material {
   0.500000;0.500000;0.500000;1.000000;;
   0.000000;
   0.000000;0.000000;0.000000;;
   1.000000;1.000000;1.000000;;
  }

  {LampMaterial}
 }
}

Mesh Ceiling {
 3;
 0.000000;2.000000;0.000000;,
 1.000000;2.000000;0.000000;,
 0.000000;3.000000;0.000000;;
 2;
 3;0,1,2;,
 3;0,2,1;;

 MeshMaterialList {
  2;
  2;
  0,
  1;

  Material {
   1.000000;1.000000;1.000000;0.500000;;
   0.000000;
   0.000000;0.000000;0.000000;;
   0.000000;0.000000;0.000000;;

   TextureFilename {
    "lamp/light.dds";
   }
  }

  { LampMaterial }
 }
}
