{
  const root = document.documentElement;
  const moving = root.classList.contains('move');
  const byId = id => document.getElementById(id);
  const all = (selector, from = document) => [...from.querySelectorAll(selector)];
  const clamp = (x, a = 0, b = 1) => Math.min(b, Math.max(a, x));
  const smooth = x => { x = clamp(x); return x * x * (3 - 2 * x); };
  const mix = (a, b, t) => a + (b - a) * t;

  // Headings rise word by word.
  all('h1, h2').forEach(heading => {
    const words = heading.textContent.trim().split(/\s+/);
    heading.textContent = '';
    words.forEach((word, i) => {
      const outer = document.createElement('span'), inner = document.createElement('span');
      outer.className = 'up';
      inner.textContent = word;
      inner.style.setProperty('--i', i);
      outer.append(inner);
      heading.append(outer, i < words.length - 1 ? ' ' : '');
    });
  });
  requestAnimationFrame(() => document.querySelector('h1').classList.add('in'));
  if (!moving) document.querySelector('.dock h2').classList.add('in');

  // ---- The room: one button moves the picture to the TV and back.
  const go = byId('go'), back = byId('back'), tv = byId('tv'), pad = byId('pad'), label = byId('padlabel');
  const hero = byId('top'), stage = byId('stage');
  let onTv = false, busy = false, touched = false, zoomed = false;

  // Maru's Home keeps playing on the TV in the room. These are the TV's corners in the 1920-wide picture.
  const corners = [[1040, 311], [1483, 311], [1474.5, 559], [1038.5, 561]];
  // The matrix that lays a flat w by h picture onto four corners, as CSS wants it.
  function onto(w, h, [a, b, c, d]) {
    const dx1 = b[0] - c[0], dx2 = d[0] - c[0], sx = a[0] - b[0] + c[0] - d[0];
    const dy1 = b[1] - c[1], dy2 = d[1] - c[1], sy = a[1] - b[1] + c[1] - d[1];
    const det = dx1 * dy2 - dx2 * dy1, g = (sx * dy2 - dx2 * sy) / det, k = (dx1 * sy - sx * dy1) / det;
    return new DOMMatrix([
      (b[0] - a[0] + g * b[0]) / w, (b[1] - a[1] + g * b[1]) / w, 0, g / w,
      (d[0] - a[0] + k * d[0]) / h, (d[1] - a[1] + k * d[1]) / h, 0, k / h,
      0, 0, 1, 0, a[0], a[1], 0, 1]);
  }
  const hangTv = () => {
    const k = stage.clientWidth / 1920;
    return onto(1600, 900, corners.map(([x, y]) => [x * k, y * k]));
  };

  function finish() {
    if (!busy) return;
    busy = false;
    label.textContent = onTv ? 'Exit to desktop' : 'Turn on the controller';
    pad.removeAttribute('aria-disabled');
    if (onTv && moving && !zoomed) {
      tv.currentTime = 0;
      tv.play().then(() => { if (onTv && !busy) tv.classList.add('on'); }, () => {});
    }
  }

  function flip() {
    if (busy) return;
    busy = true;
    onTv = !onTv;
    pad.setAttribute('aria-disabled', 'true');
    tv.classList.remove('on');
    const clip = onTv ? go : back, other = onTv ? back : go;
    const show = () => { clip.classList.add('on'); other.classList.remove('on'); };
    if (!moving) {
      clip.addEventListener('seeked', () => { show(); finish(); }, { once: true });
      clip.currentTime = Math.max(0, (clip.duration || 3.2) - 0.05);
    } else {
      clip.currentTime = 0;
      clip.play().then(() => { if (busy) show(); }, () => { if (busy) { show(); finish(); } });
    }
    setTimeout(finish, 4500);
  }
  go.addEventListener('ended', finish);
  back.addEventListener('ended', finish);
  pad.addEventListener('click', () => { touched = true; flip(); });
  if (moving) setTimeout(() => { if (!touched && !zoomed) flip(); }, 1600);

  // ---- Clips play while they are on screen, and each can be paused.
  const icon = { pause: 'M2 1h4v14H2zM10 1h4v14h-4z', play: 'M3 1v14l11-7z' };
  const held = new WeakSet();
  const watch = new IntersectionObserver(entries => entries.forEach(({ target, isIntersecting }) => {
    if (isIntersecting && !held.has(target)) {
      if (target === tv && !onTv) return;
      if (target.closest('.play') && target.paused) target.currentTime = 0;
      target.play().catch(() => {});
    } else target.pause();
  }), { threshold: 0.25 });

  all('.clip video').forEach(shown => {
    // With motion on, the clip under "One Home" is the TV from the room, brought closer.
    const video = moving && shown.id === 'homeclip' ? tv : shown;
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'pause';
    const draw = () => {
      const stopped = held.has(video);
      button.innerHTML = `<svg viewBox="0 0 16 16" aria-hidden="true"><path d="${stopped ? icon.play : icon.pause}"/></svg>`;
      button.setAttribute('aria-label', stopped ? 'Play clip' : 'Pause clip');
      button.classList.toggle('held', stopped);
    };
    button.addEventListener('click', () => {
      if (held.has(video)) { held.delete(video); video.play().catch(() => {}); }
      else { held.add(video); video.pause(); }
      draw();
    });
    if (!moving) held.add(video);
    draw();
    shown.parentElement.append(button);
    watch.observe(video);
  });

  const shot = byId('monitors');
  new IntersectionObserver(([entry]) => shot.classList.toggle('lit', entry.isIntersecting), { threshold: 0.45 }).observe(shot);

  const rise = new IntersectionObserver(entries => entries.forEach(entry => {
    if (!entry.isIntersecting) return;
    entry.target.classList.add('in');
    rise.unobserve(entry.target);
  }), { rootMargin: '0px 0px -12% 0px' });
  all('.rise').forEach(el => rise.observe(el));

  // ---- The shelf of covers. It moves along by itself until someone takes over.
  const games = ['Tidewater', 'Lanterns', 'Ember', 'Northern Lights', 'Orchard', 'Skyline Run', 'Copper Valley',
    'Driftwood', 'Glasshouse', 'Paper Planes', 'Quiet Harbour'];
  const slug = name => name.toLowerCase().replaceAll(' ', '-');
  const covers = byId('covers'), row = byId('row'), arts = byId('arts'), lamp = byId('lamp'), now = byId('now');
  let focus = 0, lastTouch = 0, coversSeen = false;

  const buttons = games.map((name, i) => {
    const button = document.createElement('button');
    button.type = 'button';
    button.setAttribute('aria-label', name);
    const img = new Image(360, 540);
    img.alt = '';
    img.loading = 'lazy';
    img.src = `media/art/${slug(name)}-cover.webp`;
    button.append(img);
    const choose = () => { if (i === focus) return; lastTouch = performance.now(); light(i); };
    // Under a mouse the cover stays where it is, so the shelf never runs away from the pointer.
    button.addEventListener('pointermove', event => {
      if (event.pointerType !== 'mouse') return;
      lastTouch = performance.now();
      if (i !== focus) { const box = button.getBoundingClientRect(); light(i, box.left + box.width / 2); }
    });
    button.addEventListener('click', choose);
    button.addEventListener('focus', choose);
    return button;
  });
  row.append(...buttons);

  function backdrop(i) {
    let img = arts.children[i];
    while (!img) { arts.append(new Image()); img = arts.children[i]; }
    if (!img.src) { img.alt = ''; img.src = `media/art/${slug(games[i])}-hero.webp`; }
    return img;
  }
  function light(i, keepAt) {
    focus = i;
    buttons.forEach((button, j) => {
      button.classList.toggle('on', j === i);
      button.tabIndex = j === i ? 0 : -1;
    });
    if (coversSeen) {
      const art = backdrop(i);
      [...arts.children].forEach(img => img.classList.toggle('on', img === art));
      backdrop((i + 1) % games.length);
    }
    now.textContent = games[i];
    // Work the places out from sizes, because the covers are still growing.
    const style = getComputedStyle(row), gap = parseFloat(style.columnGap), size = buttons[0].offsetWidth;
    const left = parseFloat(style.left), middle = left + i * (size + gap) + size * 0.69;
    const total = games.length * (size + gap) + size * 0.38 + left * 2;
    const place = keepAt === undefined ? innerWidth * 0.42 : clamp(keepAt, left + size * 0.69, innerWidth - left - size * 0.69);
    const shift = -clamp(middle - place, 0, Math.max(0, total - innerWidth));
    row.style.transform = `translateX(${shift}px)`;
    lamp.style.transform = `translateX(${middle + shift}px)`;
    now.style.transform = `translateX(${middle + shift - size * 0.69}px)`;
  }
  row.addEventListener('keydown', event => {
    const by = { ArrowRight: 1, ArrowLeft: -1 }[event.key];
    if (!by) return;
    event.preventDefault();
    buttons[clamp(focus + by, 0, games.length - 1)].focus({ preventScroll: true });
  });
  let swipe = null;
  covers.addEventListener('touchstart', event => { swipe = event.touches[0].clientX; }, { passive: true });
  covers.addEventListener('touchmove', event => {
    const dx = event.touches[0].clientX - swipe;
    if (Math.abs(dx) < 46) return;
    swipe = event.touches[0].clientX;
    lastTouch = performance.now();
    light(clamp(focus - Math.sign(dx), 0, games.length - 1));
  }, { passive: true });
  let coversOnScreen = false;
  new IntersectionObserver(([entry]) => {
    coversOnScreen = entry.isIntersecting;
    if (coversOnScreen && !coversSeen) { coversSeen = true; light(focus); }
  }, { rootMargin: '20% 0px' }).observe(covers);
  light(0);
  if (moving) setInterval(() => {
    if (coversOnScreen && !document.hidden && performance.now() - lastTouch > 6000) light((focus + 1) % games.length);
  }, 1900);

  // ---- "What did they say?": the button presses itself in time with the clip.
  const ybtn = byId('ybtn'), line = document.querySelector('.line video'), PRESS = 1.95;
  const press = () => { ybtn.classList.add('press'); setTimeout(() => ybtn.classList.remove('press'), 320); };
  let before = 0;
  function watchLine() {
    if (line.paused) return;
    if (before < PRESS && line.currentTime >= PRESS && line.currentTime < PRESS + 0.6) press();
    before = line.currentTime;
    requestAnimationFrame(watchLine);
  }
  line.addEventListener('play', () => requestAnimationFrame(watchLine));
  ybtn.addEventListener('click', () => {
    press();
    line.currentTime = PRESS + 0.05;
    before = PRESS + 0.05;
    line.play().catch(() => {});
  });

  // ---- The sideways shelf.
  const more = byId('more'), shelf = byId('shelf'), items = all('figure', shelf);
  const wideScreen = matchMedia('(min-width: 821px)');
  const pinned = () => moving && wideScreen.matches;
  let lit = 0;
  const starts = () => items.map(item => item.offsetLeft - items[0].offsetLeft);
  const travel = () => pinned() ? starts().at(-1) : shelf.scrollWidth - shelf.clientWidth;
  function lightShelf() {
    const at = pinned() ? passed(byId('shelfrun')) * travel() : shelf.scrollLeft;
    const gaps = starts().map(start => Math.abs(start - at));
    lit = gaps.indexOf(Math.min(...gaps));
    items.forEach((item, i) => item.classList.toggle('lit', i === lit));
  }
  function step(by) {
    const next = clamp(lit + by, 0, items.length - 1), left = Math.min(starts()[next], travel());
    if (pinned()) {
      const run = byId('shelfrun').getBoundingClientRect();
      scrollTo({ top: run.top + scrollY + run.height * left / travel(), behavior: 'smooth' });
    } else shelf.scrollTo({ left, behavior: moving ? 'smooth' : 'auto' });
  }
  shelf.addEventListener('scroll', () => requestAnimationFrame(lightShelf), { passive: true });
  shelf.addEventListener('keydown', event => {
    const by = { ArrowRight: 1, ArrowLeft: -1 }[event.key];
    if (by) { event.preventDefault(); step(by); }
  });
  byId('prev').addEventListener('click', () => step(-1));
  byId('next').addEventListener('click', () => step(1));

  // ---- Scenes tied to scrolling.
  // Each one is a single picture that the browser itself moves with the page, so it can't fall behind the
  // finger. Browsers without scroll timelines get the same moves, set by hand on every scroll.
  const passed = run => {
    const box = run.getBoundingClientRect();
    return clamp(-box.top / box.height);
  };
  function scene(run, parts, range = ['exit-crossing 0%', 'exit-crossing 100%']) {
    let made = [];
    const byHand = !window.ViewTimeline;
    const follow = () => {
      const box = run.getBoundingClientRect();
      const at = range[0] === 'cover 0%' ? clamp((innerHeight - box.top) / (innerHeight + box.height)) : passed(run);
      made.forEach(one => { one.currentTime = at * 1000; });
    };
    if (byHand) addEventListener('scroll', follow, { passive: true });
    return () => {
      made.forEach(one => one.cancel());
      made = parts().map(([el, frames]) => {
        // The inset keeps the page's scroll-padding out of the sums.
        if (!byHand) return el.animate(frames, {
          timeline: new ViewTimeline({ subject: run, inset: '0px' }), rangeStart: range[0], rangeEnd: range[1], fill: 'both',
        });
        const one = el.animate(frames, { duration: 1000, fill: 'both' });
        one.pause();
        return one;
      });
      if (byHand) follow();
    };
  }

  // The zoom: from the couch up to the TV, until the TV is the picture standing on the floor.
  const pin = document.querySelector('.pin'), words = document.querySelector('.words'), dockScreen = byId('dockscreen');
  const zoom = scene(byId('zoomrun'), () => {
    const base = pin.getBoundingClientRect(), box = stage.getBoundingClientRect(), end = dockScreen.getBoundingClientRect();
    const k = box.width / 1920, ox = box.left - base.left, oy = box.top - base.top;
    const hung = corners.map(([x, y]) => [x * k, y * k]);
    const middle = [0, 1].map(axis => hung.reduce((sum, corner) => sum + corner[axis], 0) / 4);
    const wide = hung[1][0] - hung[0][0];
    const goal = [end.left - base.left - ox + end.width / 2, end.top - base.top - oy + end.height / 2];
    const flat = [[-.5, -.28125], [.5, -.28125], [.5, .28125], [-.5, .28125]];
    const undo = onto(box.width, box.height, [[0, 0], [box.width, 0], [box.width, box.height], [0, box.height]])
      .multiply(onto(1600, 900, hung).inverse());
    const steps = 60;
    return [
      [stage, Array.from({ length: steps + 1 }, (_, i) => {
        // Growing by the same share each step reads as one steady walk towards the TV.
        const t = i / steps, near = mix(t, smooth(t), 0.75), width = wide * (end.width / wide) ** near;
        const part = (width - wide) / (end.width - wide);
        const quad = hung.map((corner, j) => corner.map((v, axis) =>
          mix(middle[axis], goal[axis], part) + width * mix((v - middle[axis]) / wide, flat[j][axis], near)));
        return { transform: onto(1600, 900, quad).multiply(undo).toString() };
      })],
      [words, [{ opacity: 1, transform: 'none' }, { opacity: 0, transform: 'translateY(-48px)', offset: 0.24 }, { opacity: 0, transform: 'translateY(-48px)' }]],
      [byId('shade'), [{ opacity: 1 }, { opacity: 0, offset: 0.4 }, { opacity: 0 }]],
      [byId('veil'), [{ opacity: 0 }, { opacity: 0, offset: 0.6 }, { opacity: 1, offset: 0.94 }, { opacity: 1 }]],
    ];
  });

  // The desk picture, the room and the couch each drift a little as they pass.
  const drift = (selector, from, to) => {
    const el = document.querySelector(selector);
    return scene(el.parentElement, () => [[el, [{ transform: from }, { transform: to }]]], ['cover 0%', 'cover 100%']);
  };
  const slide = scene(byId('shelfrun'), () => pinned()
    ? [[shelf, [{ transform: 'none' }, { transform: `translateX(${-travel()}px)` }]]] : []);

  function onZoom() {
    const at = passed(byId('zoomrun')), away = at > 0.004;
    if (away !== zoomed) {
      zoomed = away;
      if (away) {
        // Whatever the room was doing, the TV is on by the time the camera moves.
        touched = onTv = true;
        busy = false;
        label.textContent = 'Exit to desktop';
        pad.removeAttribute('aria-disabled');
        go.pause();
        back.pause();
        go.currentTime = Math.max(0, (go.duration || 3.2) - 0.05);
        go.classList.add('on');
        back.classList.remove('on');
        tv.classList.add('on');
        if (!held.has(tv)) tv.play().catch(() => {});
      }
      stage.classList.toggle('zoomed', away);
    }
    pin.classList.toggle('left', at > 0.24);
    pin.classList.toggle('arrived', at > 0.86);
  }

  hangTvNow();
  lightShelf();
  addEventListener('resize', () => { hangTvNow(); lightShelf(); light(focus); });
  function hangTvNow() { tv.style.transform = hangTv().toString(); }
  if (moving) {
    drift('.play .clip video', 'scale(1.2)', 'scale(1)')();
    drift('#monitors', 'scale(1.2)', 'scale(1)')();
    drift('.install > img', 'scale(1.16) translateY(3%)', 'scale(1.16) translateY(-3%)')();
    // These boxes are sized without the phone's address bar, so its coming and going changes nothing here.
    const sizes = new ResizeObserver(() => { hangTvNow(); zoom(); });
    [pin, stage, dockScreen, words].forEach(el => sizes.observe(el));
    new ResizeObserver(() => { slide(); lightShelf(); }).observe(shelf);
    addEventListener('scroll', () => { onZoom(); if (pinned()) lightShelf(); }, { passive: true });
    onZoom();
  }
}
