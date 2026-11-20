using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.UIElements;

namespace OrbitRender.UI.Toolkit
{
    internal static class VisualElementPicking
    {
        internal static T WithPicking<T>(this T element, PickingMode mode) where T : VisualElement
        {
            element.pickingMode = mode;
            return element;
        }
    }
}
