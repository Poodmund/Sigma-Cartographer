using System;
using System.Collections.Generic;
using KSP.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;


namespace SigmaCartographerPlugin
{
    /// <summary> Creates the controls of the debug menu page from code, so that the mod doesn't need any asset files. </summary>
    internal static class UIBuilder
    {
        internal const float rowHeight = 24;
        internal const float fontSize = 13;

        internal static readonly Color textColor = new Color(0.86f, 0.88f, 0.86f);
        internal static readonly Color mutedColor = new Color(0.62f, 0.66f, 0.66f);
        internal static readonly Color accentColor = new Color(0.72f, 0.85f, 0.25f);
        internal static readonly Color errorColor = new Color(1f, 0.55f, 0.4f);
        internal static readonly Color fieldColor = new Color(0.08f, 0.09f, 0.1f, 0.95f);
        internal static readonly Color buttonColor = new Color(0.27f, 0.31f, 0.34f);
        internal static readonly Color selectedColor = new Color(0.36f, 0.45f, 0.16f);
        internal static readonly Color lineColor = new Color(1f, 1f, 1f, 0.15f);

        internal static RectTransform Create(string name, Transform parent)
        {
            GameObject item = new GameObject(name, typeof(RectTransform));
            item.layer = parent.gameObject.layer;
            item.transform.SetParent(parent, false);
            return (RectTransform)item.transform;
        }

        internal static void Stretch(RectTransform item, float left = 0, float bottom = 0, float right = 0, float top = 0)
        {
            item.anchorMin = Vector2.zero;
            item.anchorMax = Vector2.one;
            item.offsetMin = new Vector2(left, bottom);
            item.offsetMax = new Vector2(-right, -top);
        }

        /// <summary> A width of 0 shares the free space with the other controls in the row. </summary>
        internal static LayoutElement Size(Component item, float width, float height)
        {
            LayoutElement layout = item.gameObject.GetComponent<LayoutElement>();
            if (layout == null) layout = item.gameObject.AddComponent<LayoutElement>();

            layout.minWidth = width;
            layout.preferredWidth = width;
            layout.flexibleWidth = width > 0 ? 0 : 1;
            layout.minHeight = height;
            layout.preferredHeight = height;
            layout.flexibleHeight = 0;
            return layout;
        }

        internal static RectTransform Column(string name, Transform parent, float spacing, int padding)
        {
            RectTransform item = Create(name, parent);
            VerticalLayoutGroup group = item.gameObject.AddComponent<VerticalLayoutGroup>();
            group.spacing = spacing;
            group.padding = new RectOffset(padding, padding, padding, padding);
            group.childControlWidth = group.childControlHeight = true;
            group.childForceExpandWidth = true;
            group.childForceExpandHeight = false;
            return item;
        }

        internal static RectTransform Row(Transform parent, float height = rowHeight)
        {
            RectTransform item = Create("Row", parent);
            HorizontalLayoutGroup group = item.gameObject.AddComponent<HorizontalLayoutGroup>();
            group.spacing = 6;
            group.childControlWidth = group.childControlHeight = true;
            group.childForceExpandWidth = false;
            group.childForceExpandHeight = true;
            group.childAlignment = TextAnchor.MiddleLeft;
            Size(item, 0, height);
            return item;
        }

        internal static Image Panel(RectTransform item, Color color)
        {
            Image image = item.gameObject.AddComponent<Image>();
            image.color = color;
            return image;
        }

        internal static TextMeshProUGUI Text(Transform parent, string text, float width = 0, float height = rowHeight)
        {
            RectTransform item = Create("Text", parent);
            TextMeshProUGUI label = item.gameObject.AddComponent<TextMeshProUGUI>();
            label.font = UISkinManager.TMPFont;
            label.fontSize = fontSize;
            label.color = textColor;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
            label.text = text;
            Size(label, width, height);
            return label;
        }

        /// <summary> Text that takes as many lines as it needs. </summary>
        internal static TextMeshProUGUI Paragraph(Transform parent, string text)
        {
            TextMeshProUGUI label = Text(parent, text);
            label.color = mutedColor;
            label.enableWordWrapping = true;
            label.overflowMode = TextOverflowModes.Overflow;
            label.alignment = TextAlignmentOptions.TopLeft;

            LayoutElement layout = label.GetComponent<LayoutElement>();
            layout.minWidth = 0;
            layout.preferredWidth = layout.preferredHeight = -1;
            layout.minHeight = 0;
            return label;
        }

        internal static void Header(Transform parent, string text)
        {
            TextMeshProUGUI label = Text(parent, text, 0, 26);
            label.fontStyle = FontStyles.Bold;
            label.color = accentColor;
            label.alignment = TextAlignmentOptions.BottomLeft;

            RectTransform line = Create("Line", parent);
            Panel(line, lineColor).raycastTarget = false;
            Size(line, 0, 1);
        }

        internal static Button Button(Transform parent, string text, Action onClick, float width = 0, float height = rowHeight)
        {
            RectTransform item = Create("Button", parent);
            Image image = Panel(item, Color.white);
            Button button = item.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            SetColor(button, buttonColor);
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(() => onClick());
            Size(button, width, height);

            TextMeshProUGUI label = Text(item, text);
            label.alignment = TextAlignmentOptions.Midline;
            Stretch(label.rectTransform, 6, 0, 6, 0);
            return button;
        }

        internal static void SetColor(Selectable control, Color color)
        {
            ColorBlock colors = ColorBlock.defaultColorBlock;
            colors.normalColor = color;
            colors.highlightedColor = Color.Lerp(color, Color.white, 0.15f);
            colors.selectedColor = color;
            colors.pressedColor = Color.Lerp(color, Color.black, 0.25f);
            colors.disabledColor = new Color(color.r, color.g, color.b, 0.35f);
            colors.fadeDuration = 0.05f;
            control.colors = colors;
        }

        internal static void SetEnabled(Selectable control, bool enabled)
        {
            control.interactable = enabled;
            foreach (TextMeshProUGUI label in control.GetComponentsInChildren<TextMeshProUGUI>(true))
                label.alpha = enabled ? 1 : 0.4f;
        }

        internal static Toggle Toggle(Transform parent, string text, bool value, Action<bool> onChange, float width = 0, bool enabled = true)
        {
            RectTransform item = Create("Toggle", parent);
            Panel(item, Color.clear);     // makes the text clickable too

            RectTransform box = Create("Box", item);
            box.anchorMin = box.anchorMax = box.pivot = new Vector2(0, 0.5f);
            box.sizeDelta = new Vector2(16, 16);
            box.anchoredPosition = new Vector2(1, 0);
            Image background = Panel(box, Color.white);

            RectTransform mark = Create("Mark", box);
            Stretch(mark, 3, 3, 3, 3);
            Image check = Panel(mark, accentColor);

            TextMeshProUGUI label = Text(item, text);
            Stretch(label.rectTransform, 23, 0, 0, 0);

            Toggle toggle = item.gameObject.AddComponent<Toggle>();
            toggle.targetGraphic = background;
            toggle.graphic = check;
            toggle.isOn = value;
            toggle.navigation = new Navigation { mode = Navigation.Mode.None };
            SetColor(toggle, new Color(0.2f, 0.23f, 0.25f));
            SetEnabled(toggle, enabled);
            toggle.onValueChanged.AddListener(v => onChange(v));
            Size(toggle, width, rowHeight);
            return toggle;
        }

        /// <summary> A text field. If accept returns false, the text goes back to what it was. </summary>
        internal static TMP_InputField Input(Transform parent, string value, Func<string, bool> accept, float width = 0, string hint = null)
        {
            RectTransform item = Create("Input", parent);
            item.gameObject.SetActive(false);     // the field needs its parts before it wakes up
            Image background = Panel(item, Color.white);

            RectTransform view = Create("View", item);
            Stretch(view, 6, 2, 6, 2);

            // Not a RectMask2D: inside another one, it stops hiding the text once the field is scrolled out of view
            Panel(view, Color.white).raycastTarget = false;
            view.gameObject.AddComponent<Mask>().showMaskGraphic = false;

            TextMeshProUGUI text = Text(view, "");
            Stretch(text.rectTransform);
            text.overflowMode = TextOverflowModes.Overflow;
            text.richText = false;

            TMP_InputField field = item.gameObject.AddComponent<TMP_InputField>();
            field.textViewport = view;
            field.textComponent = text;
            field.targetGraphic = background;
            field.fontAsset = UISkinManager.TMPFont;
            field.pointSize = fontSize;
            field.richText = false;
            field.lineType = TMP_InputField.LineType.SingleLine;
            field.caretColor = textColor;
            field.customCaretColor = true;
            field.selectionColor = new Color(0.4f, 0.55f, 0.15f, 0.6f);
            field.navigation = new Navigation { mode = Navigation.Mode.None };
            SetColor(field, fieldColor);

            if (hint != null)
            {
                TextMeshProUGUI placeholder = Text(view, hint);
                Stretch(placeholder.rectTransform);
                placeholder.color = new Color(1, 1, 1, 0.3f);
                field.placeholder = placeholder;
            }

            field.text = value;
            string last = value;

            field.onSelect.AddListener(_ => InputLockManager.SetControlLock(ControlTypes.KEYBOARDINPUT, DebugMenu.lockID));
            field.onDeselect.AddListener(_ => InputLockManager.RemoveControlLock(DebugMenu.lockID));
            field.onEndEdit.AddListener(text2 =>
            {
                if (text2 == last) return;
                if (accept(text2.Trim())) last = field.text;
                else field.text = last;
            });

            Size(field, width, rowHeight);
            item.gameObject.SetActive(true);
            return field;
        }

        internal static ScrollRect Scroll(Transform parent, out RectTransform content)
        {
            RectTransform item = Create("Scroll", parent);
            Panel(item, new Color(0, 0, 0, 0.2f));

            RectTransform view = Create("View", item);
            Stretch(view, 0, 0, 14, 0);
            view.gameObject.AddComponent<RectMask2D>();

            content = Column("Content", view, 3, 8);
            content.anchorMin = new Vector2(0, 1);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(0.5f, 1);
            content.offsetMin = content.offsetMax = Vector2.zero;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            RectTransform bar = Create("Bar", item);
            bar.anchorMin = new Vector2(1, 0);
            bar.anchorMax = Vector2.one;
            bar.pivot = new Vector2(1, 0.5f);
            bar.sizeDelta = new Vector2(12, 0);
            bar.anchoredPosition = Vector2.zero;
            Panel(bar, fieldColor);

            RectTransform handle = Create("Handle", bar);
            Stretch(handle, 1, 1, 1, 1);
            Image handleImage = Panel(handle, Color.white);

            Scrollbar scrollbar = bar.gameObject.AddComponent<Scrollbar>();
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.handleRect = handle;
            scrollbar.targetGraphic = handleImage;
            scrollbar.navigation = new Navigation { mode = Navigation.Mode.None };
            SetColor(scrollbar, buttonColor);

            ScrollRect scroll = item.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = view;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 30;
            scroll.verticalScrollbar = scrollbar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
            return scroll;
        }

        internal static void Clear(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                GameObject child = parent.GetChild(i).gameObject;
                child.SetActive(false);
                child.transform.SetParent(null, false);
                UnityEngine.Object.Destroy(child);
            }
        }
    }

    internal struct Option<T>
    {
        internal readonly string text;
        internal readonly T value;

        internal Option(string text, T value)
        {
            this.text = text;
            this.value = value;
        }

        internal static Option<T> Of(T value)
        {
            return new Option<T>(value.ToString(), value);
        }
    }
}
