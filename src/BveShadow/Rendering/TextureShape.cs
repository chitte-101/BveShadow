using SlimDX.Direct3D9;

using BveShadow.Core;

namespace BveShadow.Rendering
{
    /// <summary>
    /// テクスチャのアルファを測った結果です。判断そのものは <see cref="AlphaShape"/> にあり、
    /// ここでは D3D のテクスチャから来る情報だけを足します。
    /// </summary>
    internal sealed class TextureShape : AlphaShape
    {
        public Format Format;
    }
}
