using System;

using SlimDX;

namespace BveShadow.Rendering
{
    /// <summary>SlimDX の物を、メモリを確保せずに調べる口です。</summary>
    internal static class ComObjects
    {
        /// <summary>
        /// 破棄した (Dispose した) 物かどうかです。null も破棄したものとみなします。
        /// SlimDX の Disposed は、呼ぶたびに SlimDX 全体の表を鍵を掛けて引き、そのたびに IntPtr の箱 (24 バイト) を作ります。
        /// 影マップ・重ね描き・AO では描画 1 回ごとに調べる (1 フレームに数千回) ので、こちらを使います。
        /// Dispose すると COM のポインターが 0 になるので、それで見分けます (SlimDX の Disposed も、まずそれを見ます)。
        /// </summary>
        public static bool IsDisposed(ComObject value) => value is null || value.ComPointer == IntPtr.Zero;
    }
}
