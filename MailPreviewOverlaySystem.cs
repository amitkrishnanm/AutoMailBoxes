using Game;
using Game.Rendering;
using Unity.Entities;
using UnityEngine;

namespace AutoMailBoxes
{
    /// <summary>
    /// Renders 3D projected preview markers on planned uncovered mailbox positions while the UI panel is open.
    /// </summary>
    [UpdateBefore(typeof(OverlayRenderSystem))]
    public partial class MailPreviewOverlaySystem : GameSystemBase
    {
        private OverlayRenderSystem m_OverlayRenderSystem;
        private AutoMailBoxSystem m_AutoMailBoxSystem;
        private AutoMailBoxesUISystem m_UISystem;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_OverlayRenderSystem = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            m_AutoMailBoxSystem = World.GetOrCreateSystemManaged<AutoMailBoxSystem>();
            m_UISystem = World.GetOrCreateSystemManaged<AutoMailBoxesUISystem>();
        }

        protected override void OnUpdate()
        {
            var s = Mod.setting;
            if (s == null || !s.ShowOverlay)
                return;

            if (m_UISystem == null) m_UISystem = World.GetExistingSystemManaged<AutoMailBoxesUISystem>();
            if (m_UISystem == null || !m_UISystem.IsPanelVisible)
                return;

            if (m_AutoMailBoxSystem == null) m_AutoMailBoxSystem = World.GetExistingSystemManaged<AutoMailBoxSystem>();
            if (m_AutoMailBoxSystem == null)
                return;

            var spots = m_AutoMailBoxSystem.LastReport.PlannedSpots;
            if (spots == null || spots.Count == 0)
                return;

            if (m_OverlayRenderSystem == null)
                m_OverlayRenderSystem = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            if (m_OverlayRenderSystem == null)
                return;

            var buffer = m_OverlayRenderSystem.GetBuffer(out var deps);
            deps.Complete();

            Color pinOutline = new Color(0.95f, 0.98f, 1.0f, 0.95f);
            Color pinFill = new Color(0.16f, 0.62f, 0.96f, 0.92f);
            Color rangeOutline = new Color(0.20f, 0.72f, 0.98f, 0.40f);
            Color rangeFill = new Color(0.20f, 0.72f, 0.98f, 0.06f);

            for (int i = 0; i < spots.Count; i++)
            {
                var spot = spots[i];
                // Outer coverage hint ring
                buffer.DrawCircle(
                    rangeOutline,
                    rangeFill,
                    1.2f,
                    OverlayRenderSystem.StyleFlags.Projected,
                    default,
                    spot.Position,
                    spot.EstimatedRadius * 0.4f
                );

                // Inner curb placement pin
                buffer.DrawCircle(
                    pinOutline,
                    pinFill,
                    0.9f,
                    OverlayRenderSystem.StyleFlags.Projected,
                    default,
                    spot.Position,
                    5.5f
                );
            }

            m_OverlayRenderSystem.AddBufferWriter(default);
        }
    }
}
