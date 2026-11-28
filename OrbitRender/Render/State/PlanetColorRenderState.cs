using System;
using System.Collections.Generic;
using UnityEngine;
namespace OrbitRender.Render.State
{
    internal sealed class PlanetColorRenderState : IDisposable
    {
        private readonly Dictionary<scrPlanet, PlanetColor> original = new Dictionary<scrPlanet, PlanetColor>();
        private readonly PlanetColor fire, ice;

        internal PlanetColorRenderState(string fireValue, string iceValue)
        {
            fire = ParseColor(fireValue);
            ice = ParseColor(iceValue);
            Apply();
        }

        private static PlanetColor ParseColor(string value)
        {
            if (Enum.TryParse(value, out PlanetColorPreset preset)
                && Enum.IsDefined(typeof(PlanetColorPreset), preset) && preset != PlanetColorPreset.Custom)
                return new PlanetColor(preset);
            if (ColorUtility.TryParseHtmlString(value, out var color))
                return new PlanetColor(color);
            throw new ArgumentException("Invalid planet color.", nameof(value));
        }

        // Resources.FindObjectsOfTypeAll scans every loaded object and allocates,
        // so only rescan occasionally and iterate a cached list in between.
        private const int RefreshIntervalFrames = 5;
        private readonly List<scrPlanet> planets = new List<scrPlanet>();
        private readonly HashSet<scrPlanet> knownPlanets = new HashSet<scrPlanet>();
        private int refreshFrame;

        private void RefreshPlanets() {
            foreach (var planet in Resources.FindObjectsOfTypeAll<scrPlanet>()) {
                if (planet == null || !planet.gameObject.scene.IsValid()) continue;
                if (knownPlanets.Add(planet)) planets.Add(planet);
            }
        }

        internal void Apply() {
            if (planets.Count == 0 || Time.frameCount >= refreshFrame) {
                RefreshPlanets();
                refreshFrame = Time.frameCount + RefreshIntervalFrames;
            }
            for (var i = 0; i < planets.Count; i++) {
                var planet = planets[i];
                if (planet == null || planet.planetRenderer == null) continue;
                if (!original.ContainsKey(planet)) original.Add(planet, planet.planetRenderer.planetColor);
                var color = planet.isRed ? fire : ice;
                if (planet.planetRenderer.planetColor != color) planet.planetRenderer.SetColor(color, planet.isRed);
            }
        }
        public void Dispose() {
            foreach (var pair in original)
                if (pair.Key != null && pair.Key.planetRenderer != null) pair.Key.planetRenderer.SetColor(pair.Value, pair.Key.isRed);
            original.Clear();
            planets.Clear();
            knownPlanets.Clear();
        }
    }
}
