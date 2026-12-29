using UnityEngine;

namespace VolumetricPlasma
{
    /// <summary>
    /// Cleanly suppresses KSP's stock 2D/cone AerodynamicsFX reentry mesh, flames, AND stock strobe fxLight
    /// whenever VolumetricPlasma is active, without interfering with stock heating, FAR, RealHeat, or VaporCones.
    /// </summary>
    public class StockReentrySuppressor
    {
        private AerodynamicsFX _aeroFX;
        private bool _suppressed;

        public void UpdateSuppression(bool shouldSuppress)
        {
            if (_aeroFX == null)
            {
                _aeroFX = UnityEngine.Object.FindObjectOfType<AerodynamicsFX>();
                if (_aeroFX == null) return;
            }

            bool inReentryRegime = _aeroFX.state > 0.25f;

            if (shouldSuppress && inReentryRegime)
            {
                _aeroFX.FxScalar = 0f;
                if (_aeroFX.fxLight != null)
                {
                    _aeroFX.fxLight.enabled = false;
                    _aeroFX.fxLight.intensity = 0f;
                }

                if (!_suppressed)
                {
                    SetAeroFxRenderersEnabled(false);
                    _suppressed = true;
                }
            }
            else if (_suppressed)
            {
                if (_aeroFX.fxLight != null)
                    _aeroFX.fxLight.enabled = true;
                SetAeroFxRenderersEnabled(true);
                _suppressed = false;
            }
        }

        private void SetAeroFxRenderersEnabled(bool enabled)
        {
            if (_aeroFX == null) return;
            var rends = _aeroFX.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rends.Length; i++)
            {
                if (rends[i] != null)
                    rends[i].enabled = enabled;
            }
        }

        public void Restore()
        {
            if (_suppressed)
            {
                if (_aeroFX != null && _aeroFX.fxLight != null)
                    _aeroFX.fxLight.enabled = true;
                SetAeroFxRenderersEnabled(true);
                _suppressed = false;
            }
        }
    }
}
