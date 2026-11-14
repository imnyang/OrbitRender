using UnityEngine;

namespace OrbitRender.OneJsRuntime
{
    public static class RuntimeSupport
    {
        // Unity 6.3 adds a span constructor; resolve the overload against Unity's BCL.
        public static TextAsset CreateTextAsset(string text) => new TextAsset(text);
    }
}
