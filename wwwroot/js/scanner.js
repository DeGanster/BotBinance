window.scannerSounds = (function () {
    let audioContext = null;

    function getContext() {
        if (!audioContext) {
            audioContext = new (window.AudioContext || window.webkitAudioContext)();
        }
        return audioContext;
    }

    function playTone(ctx, frequency, startTime, duration, type, volume) {
        const osc = ctx.createOscillator();
        const gain = ctx.createGain();
        osc.type = type;
        osc.frequency.setValueAtTime(frequency, startTime);
        gain.gain.setValueAtTime(volume, startTime);
        gain.gain.exponentialRampToValueAtTime(0.001, startTime + duration);
        osc.connect(gain);
        gain.connect(ctx.destination);
        osc.start(startTime);
        osc.stop(startTime + duration);
    }

    return {
        init: function () {
            const ctx = getContext();
            if (ctx.state === 'suspended') {
                ctx.resume();
            }
        },

        playCash: function () {
            try {
                const ctx = getContext();
                if (ctx.state === 'suspended') {
                    ctx.resume();
                }

                const t = ctx.currentTime;

                // "Cha" — monedas cayendo
                playTone(ctx, 880, t, 0.12, 'sine', 0.25);
                playTone(ctx, 1175, t + 0.04, 0.15, 'sine', 0.2);
                playTone(ctx, 1568, t + 0.08, 0.25, 'triangle', 0.18);

                // "Ching" — campana de caja registradora
                playTone(ctx, 2093, t + 0.14, 0.35, 'sine', 0.22);
                playTone(ctx, 2637, t + 0.16, 0.3, 'sine', 0.12);
            } catch (e) {
                // Navegador bloqueó audio o no hay soporte.
            }
        }
    };
})();
