(function () {
    const charts = {};

    function ensureChartJs() {
        if (window.Chart) return Promise.resolve();
        return new Promise((resolve, reject) => {
            const s = document.createElement('script');
            s.src = 'https://cdn.jsdelivr.net/npm/chart.js@4.4.4/dist/chart.umd.min.js';
            s.onload = () => resolve();
            s.onerror = reject;
            document.head.appendChild(s);
        });
    }

    async function create(id, canvas) {
        await ensureChartJs();
        if (charts[id]) {
            charts[id].destroy();
            delete charts[id];
        }
        const ctx = canvas.getContext('2d');
        const grad = ctx.createLinearGradient(0, 0, 0, 220);
        grad.addColorStop(0, 'rgba(15, 110, 86, 0.18)');
        grad.addColorStop(1, 'rgba(15, 110, 86, 0.0)');

        charts[id] = new Chart(ctx, {
            type: 'line',
            data: {
                labels: [],
                datasets: [{
                    data: [],
                    borderColor: '#0F6E56',
                    backgroundColor: grad,
                    borderWidth: 2,
                    tension: 0.3,
                    fill: true,
                    pointRadius: 0,
                    pointHoverRadius: 4,
                    pointHoverBackgroundColor: '#0F6E56'
                }]
            },
            options: {
                responsive: true,
                maintainAspectRatio: false,
                animation: { duration: 300 },
                plugins: {
                    legend: { display: false },
                    tooltip: {
                        callbacks: {
                            label: (ctx) => ctx.parsed.y.toFixed(2).replace('.', ',') + '%'
                        }
                    }
                },
                scales: {
                    x: {
                        ticks: { color: '#475467', maxRotation: 0, autoSkip: true, maxTicksLimit: 6 },
                        grid: { display: false }
                    },
                    y: {
                        ticks: {
                            color: '#475467',
                            callback: (v) => v.toFixed(1).replace('.', ',') + '%'
                        },
                        grid: { color: 'rgba(15, 23, 42, 0.06)' }
                    }
                }
            }
        });
    }

    function update(id, labels, values) {
        const chart = charts[id];
        if (!chart) return;
        chart.data.labels = labels;
        chart.data.datasets[0].data = values;
        chart.update('none');
    }

    function destroy(id) {
        const chart = charts[id];
        if (!chart) return;
        chart.destroy();
        delete charts[id];
    }

    window.scannerChart = { create, update, destroy };
})();

(function () {
    function scrollBottom(el) {
        if (!el) return;
        el.scrollTop = el.scrollHeight;
    }
    window.scannerFeed = { scrollBottom };
})();

(function () {
    function attention() {
        // beep curto via WebAudio + título piscando
        try {
            const ctx = new (window.AudioContext || window.webkitAudioContext)();
            const o = ctx.createOscillator();
            const g = ctx.createGain();
            o.connect(g); g.connect(ctx.destination);
            o.type = 'sine'; o.frequency.value = 880;
            g.gain.value = 0.0001;
            o.start();
            g.gain.exponentialRampToValueAtTime(0.15, ctx.currentTime + 0.02);
            g.gain.exponentialRampToValueAtTime(0.0001, ctx.currentTime + 0.5);
            o.stop(ctx.currentTime + 0.55);
            setTimeout(() => {
                const o2 = ctx.createOscillator();
                const g2 = ctx.createGain();
                o2.connect(g2); g2.connect(ctx.destination);
                o2.type = 'sine'; o2.frequency.value = 1320;
                g2.gain.value = 0.0001;
                o2.start();
                g2.gain.exponentialRampToValueAtTime(0.15, ctx.currentTime + 0.02);
                g2.gain.exponentialRampToValueAtTime(0.0001, ctx.currentTime + 0.5);
                o2.stop(ctx.currentTime + 0.55);
            }, 250);
        } catch (e) { /* user didn't interact yet, audio blocked */ }

        const original = document.title;
        let count = 0;
        const blink = setInterval(() => {
            document.title = (count++ % 2 === 0) ? "⚡ AÇÃO REQUERIDA — " + original : original;
            if (count > 20) { clearInterval(blink); document.title = original; }
        }, 700);
    }
    window.scannerExec = { attention };
})();
