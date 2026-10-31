// Opt-in measurements for the MotionAudit probes: frame intervals, long tasks and the browser's
// own input-to-next-paint durations (Event Timing). Nothing runs until start() is called.
interface PerfReport {
  marks: { name: string; time: number }[];
  frames: number[];
  longTasks: number[];
  events: { name: string; duration: number; delay: number }[];
  scrollResponse: number[];
}

let recording = false;
let report: PerfReport = { marks: [], frames: [], longTasks: [], events: [], scrollResponse: [] };
let last = 0;
let observers: PerformanceObserver[] = [];
let wheelAt = 0;

function frame(time: number) {
  if (!recording) return;
  if (last) report.frames.push(time - last);
  last = time;
  requestAnimationFrame(frame);
}

export const perf = {
  mark(name: string) { if (recording) report.marks.push({ name, time: performance.timeOrigin + performance.now() }); },
  start() {
    report = { marks: [], frames: [], longTasks: [], events: [], scrollResponse: [] };
    recording = true;
    last = 0;
    requestAnimationFrame(frame);
    const tasks = new PerformanceObserver(list => list.getEntries().forEach(entry => report.longTasks.push(entry.duration)));
    tasks.observe({ type: 'longtask' });
    const events = new PerformanceObserver(list => list.getEntries().forEach(entry => {
      const timing = entry as PerformanceEventTiming;
      report.events.push({ name: timing.name, duration: timing.duration, delay: timing.processingStart - timing.startTime });
    }));
    events.observe({ type: 'event', durationThreshold: 16 } as PerformanceObserverInit);
    observers = [tasks, events];
  },
  stop(): PerfReport {
    recording = false;
    observers.forEach(observer => observer.disconnect());
    return report;
  },
};

// Wheel to first scroll movement, for scroll responsiveness.
window.addEventListener('wheel', event => { if (recording && !wheelAt) wheelAt = event.timeStamp; }, { capture: true, passive: true });
document.addEventListener('scroll', event => {
  if (recording && wheelAt) { report.scrollResponse.push(event.timeStamp - wheelAt); wheelAt = 0; }
}, { capture: true, passive: true });
