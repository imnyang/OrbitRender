using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace OrbitRender.UI.Export
{
    internal sealed class ExportOption
    {
        public string id, label, group;
        internal ExportOption(string id, string label, string group = null) { this.id = id; this.label = label; this.group = group; }
    }

    internal sealed class ExportControl
    {
        public string key, kind, label, error = "", action = "";
        public object value;
        public bool disabled;
        public float min, max;
        public ExportOption[] options = new ExportOption[0];
    }

    internal sealed class ExportQueueRow
    {
        public string id, caption, error, output;
        public bool canMoveUp, canMoveDown, removable, canOpen;
    }

    internal sealed class ExportView
    {
        public int tab, revision, focusSerial, focusCursor;
        public string title, closeLabel, message, focusField, selectionHint;
        public string[] tabs;
        public string[] sectionLabels;
        public ExportControl[] controls, footer, actions;
        public ExportQueueRow[] queue;
        public string[] queueLabels;
        public bool messageIsError;
        public string variableLabel;
        public ExportOption[] variables;
    }
}
