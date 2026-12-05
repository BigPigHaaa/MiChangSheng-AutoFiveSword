using System;
using UnityEngine;
using UnityEngine.UI;
using YSGame.Fight;

namespace AutoFiveSword
{
    /// <summary>战斗界面「自动五行剑」实体按钮</summary>
    public static class FightButton
    {
        private static GameObject _go;
        private static Text _label;
        private static Image _bg;
        private static Action _onClick;
        private static bool _visible = true;

        public static bool Exists
        {
            get { return _go != null; }
        }

        public static void Ensure(UIFightPanel panel, Action onClick, float offX, float offY)
        {
            if (panel == null)
            {
                return;
            }
            _onClick = onClick;

            if (_go != null)
            {
                Reposition(panel, offX, offY);
                return;
            }

            try
            {
                Create(panel);
                Reposition(panel, offX, offY);
                SetVisible(_visible);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("创建按钮失败: " + ex);
                _go = null;
            }
        }

        private static void Create(UIFightPanel panel)
        {
            _go = new GameObject("AutoFiveSwordBtn", typeof(RectTransform), typeof(Image), typeof(Button));

            var rt = (RectTransform)_go.transform;
            rt.sizeDelta = new Vector2(160f, 46f);

            _bg = _go.GetComponent<Image>();
            var sp = FindSprite(panel);
            _bg.sprite = sp;
            _bg.type = (sp != null && sp.border != Vector4.zero) ? Image.Type.Sliced : Image.Type.Simple;
            _bg.color = new Color(0.11f, 0.16f, 0.26f, 0.93f);

            var btn = _go.GetComponent<Button>();
            btn.targetGraphic = _bg;
            btn.onClick.AddListener(delegate
            {
                if (_onClick != null)
                {
                    _onClick();
                }
            });

            var tgo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            tgo.transform.SetParent(_go.transform, false);
            var trt = (RectTransform)tgo.transform;
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = Vector2.zero;
            trt.offsetMax = Vector2.zero;

            _label = tgo.GetComponent<Text>();
            _label.font = FindFont(panel);
            _label.fontSize = 22;
            _label.alignment = TextAnchor.MiddleCenter;
            _label.color = new Color(1f, 0.93f, 0.72f, 1f);
            _label.raycastTarget = false;
            _label.horizontalOverflow = HorizontalWrapMode.Overflow;
            _label.verticalOverflow = VerticalWrapMode.Overflow;
            _label.text = "自动五行剑";

            var outline = tgo.AddComponent<Outline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.85f);
            outline.effectDistance = new Vector2(1.5f, -1.5f);
            outline.useGraphicAlpha = false;
        }

        private static Sprite FindSprite(UIFightPanel panel)
        {
            try
            {
                if (panel.TaoPaoBtn != null && panel.TaoPaoBtn.targetImage != null && panel.TaoPaoBtn.targetImage.sprite != null)
                {
                    return panel.TaoPaoBtn.targetImage.sprite;
                }
            }
            catch
            {
            }
            try
            {
                if (panel.LingQiSprites != null && panel.LingQiSprites.Count > 0)
                {
                    return panel.LingQiSprites[0];
                }
            }
            catch
            {
            }
            var imgs = panel.GetComponentsInChildren<Image>(true);
            for (int i = 0; i < imgs.Length; i++)
            {
                if (imgs[i] != null && imgs[i].sprite != null)
                {
                    return imgs[i].sprite;
                }
            }
            return null;
        }

        private static Font FindFont(UIFightPanel panel)
        {
            try
            {
                if (panel.FightJiLu != null && panel.FightJiLu.JiLuText != null && panel.FightJiLu.JiLuText.font != null)
                {
                    return panel.FightJiLu.JiLuText.font;
                }
            }
            catch
            {
            }
            var texts = panel.GetComponentsInChildren<Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                if (texts[i] != null && texts[i].font != null)
                {
                    return texts[i].font;
                }
            }
            try
            {
                return Font.CreateDynamicFontFromOSFont(new[] { "微软雅黑", "Microsoft YaHei", "SimHei" }, 22);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>贴在神通区第一格的正上方</summary>
        private static void Reposition(UIFightPanel panel, float offX, float offY)
        {
            if (_go == null)
            {
                return;
            }
            var rt = (RectTransform)_go.transform;
            RectTransform anchor = FindAnchor(panel);

            Transform root = panel.transform;
            var canvas = panel.GetComponentInParent<Canvas>();
            if (canvas != null)
            {
                root = canvas.rootCanvas != null ? canvas.rootCanvas.transform : canvas.transform;
            }

            if (_go.transform.parent != root)
            {
                _go.transform.SetParent(root, false);
                _go.transform.SetAsLastSibling();
            }

            if (anchor == null)
            {
                rt.anchorMin = new Vector2(0.5f, 0f);
                rt.anchorMax = new Vector2(0.5f, 0f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = new Vector2(offX, 150f + offY);
                return;
            }

            // 用世界坐标定位，anchor 是神通格
            Vector3 topCenter = anchor.TransformPoint(new Vector3(anchor.rect.xMin + anchor.rect.width * 0.5f, anchor.rect.yMax, 0f));
            float scaleY = rt.lossyScale.y;
            if (scaleY <= 0.0001f)
            {
                scaleY = 1f;
            }
            rt.position = topCenter + new Vector3(offX, (rt.rect.height * 0.5f + 10f) * scaleY + offY, 0f);
        }

        private static RectTransform FindAnchor(UIFightPanel panel)
        {
            try
            {
                if (panel.FightSkills != null)
                {
                    for (int i = 0; i < panel.FightSkills.Count; i++)
                    {
                        var item = panel.FightSkills[i];
                        if (item == null)
                        {
                            continue;
                        }
                        var rt = item.transform as RectTransform;
                        if (rt == null || !item.gameObject.activeInHierarchy)
                        {
                            continue;
                        }
                        if (rt.rect.width < 10f || rt.rect.height < 10f)
                        {
                            continue;
                        }
                        return rt;
                    }
                }
            }
            catch
            {
            }
            try
            {
                if (panel.TaoPaoBtn != null)
                {
                    return panel.TaoPaoBtn.transform as RectTransform;
                }
            }
            catch
            {
            }
            return null;
        }

        public static void SetVisible(bool visible)
        {
            _visible = visible;
            if (_go != null && _go.activeSelf != visible)
            {
                _go.SetActive(visible);
            }
        }

        public static void Destroy()
        {
            if (_go != null)
            {
                UnityEngine.Object.Destroy(_go);
            }
            _go = null;
            _label = null;
            _bg = null;
        }

        public static void SetRunning(bool running, int done, int total)
        {
            if (_go == null)
            {
                return;
            }
            if (_label == null)
            {
                return;
            }
            if (running)
            {
                _label.text = string.Format("运行中 {0}/{1}", done, total);
                if (_bg != null)
                {
                    _bg.color = new Color(0.24f, 0.13f, 0.13f, 0.93f);
                }
            }
            else
            {
                _label.text = "自动五行剑";
                if (_bg != null)
                {
                    _bg.color = new Color(0.11f, 0.16f, 0.26f, 0.93f);
                }
            }
        }
    }
}
