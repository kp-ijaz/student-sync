// Optional enhancements. Navigation, grade selection and FAQs work without JavaScript.
(() => {
    const site = document.querySelector('.site:not(.preview)');
    if (!site) return;
    const menu = site.querySelector('.site-menu');
    menu?.addEventListener('click', event => {
        if (event.target.closest('a')) menu.open = false;
    });
    document.addEventListener('keydown', event => {
        if (event.key === 'Escape' && menu?.open) {
            menu.open = false;
            menu.querySelector('summary').focus();
        }
    });
    document.addEventListener('click', event => {
        if (menu?.open && !menu.contains(event.target)) menu.open = false;
    });

    const catalogue = site.querySelector('#site-catalogue');
    const search = site.querySelector('.site-search input');
    if (catalogue && search) {
        const tools = site.querySelector('.site-catalogue-tools');
        const status = site.querySelector('.site-filter-status');
        const empty = site.querySelector('.site-search-empty');
        const filter = () => {
            const query = search.value.trim().toLocaleLowerCase();
            let count = 0;
            for (const list of catalogue.querySelectorAll('.site-class-list')) {
                const active = getComputedStyle(list).display !== 'none';
                for (const item of list.querySelectorAll('[data-subject]')) {
                    const matches = item.dataset.subject.toLocaleLowerCase().includes(query);
                    item.hidden = !matches;
                    if (active && matches) count++;
                }
            }
            status.textContent = `${count} ${count === 1 ? 'subject' : 'subjects'} to explore`;
            empty.hidden = count > 0;
        };
        tools.hidden = false;
        search.addEventListener('input', filter);
        catalogue.addEventListener('change', filter);
        site.querySelector('.site-clear-search').addEventListener('click', () => {
            search.value = '';
            filter();
            search.focus();
        });
        // Browsers may restore radio and search values when returning from a subject page.
        window.addEventListener('pageshow', filter);
        filter();
    }

    // Progressive enhancement: every directory card is visible when scripts are unavailable.
    site.querySelectorAll('[data-directory]').forEach(directory => {
        const input = directory.querySelector('[data-directory-search]');
        const select = directory.querySelector('[data-directory-filter]');
        const items = [...directory.querySelectorAll('[data-directory-item]')];
        if (!items.length) return;
        const count = directory.querySelector('[data-directory-count]');
        const empty = directory.querySelector('[data-directory-empty]');
        const filter = () => {
            const query = input.value.trim().toLocaleLowerCase();
            let visible = 0;
            items.forEach(item => {
                item.hidden = !item.dataset.search.toLocaleLowerCase().includes(query)
                    || Boolean(select?.value && item.dataset.filter !== select.value);
                if (!item.hidden) visible++;
            });
            count.textContent = `${visible} of ${items.length} ${directory.dataset.directory} shown`;
            empty.hidden = visible > 0;
        };
        directory.querySelector('.site-directory-tools').hidden = false;
        input.addEventListener('input', filter);
        select?.addEventListener('change', filter);
        directory.querySelectorAll('[data-directory-reset]').forEach(button => button.addEventListener('click', () => {
            input.value = '';
            if (select) select.value = '';
            filter();
            input.focus();
        }));
        window.addEventListener('pageshow', filter);
        filter();
    });

    const planner = site.querySelector('[data-study-planner]');
    if (planner) {
        planner.hidden = false;
        const form = planner.querySelector('form');
        const result = planner.querySelector('[data-plan-result]');
        const error = planner.querySelector('[data-planner-error]');
        const subjectsInput = form.elements.namedItem('subjects');
        // Invalidate the displayed plan when inputs change, so a stale plan cannot be printed.
        form.addEventListener('input', () => { result.hidden = true; error.textContent = ''; });
        form.addEventListener('submit', event => {
            event.preventDefault();
            const data = new FormData(form);
            const subjects = [...new Set(String(data.get('subjects')).split(',').map(s => s.trim()).filter(Boolean))];
            const days = data.getAll('day');
            if (!subjects.length || subjects.length > 5 || !days.length) {
                error.textContent = !subjects.length ? 'Enter at least one subject.' : subjects.length > 5 ? 'Choose up to five subjects for this plan.' : 'Choose at least one study day.';
                if (!subjects.length || subjects.length > 5) subjectsInput.focus();
                else form.querySelector('[name="day"]').focus();
                return;
            }
            error.textContent = '';
            const minutes = Number(data.get('minutes'));
            const container = planner.querySelector('[data-plan-days]');
            container.replaceChildren();
            // Give every requested subject a slot, even when there are fewer days than subjects.
            days.forEach((day, index) => {
                const assigned = subjects.length <= days.length ? [subjects[index % subjects.length]] : subjects.filter((_, i) => i % days.length === index);
                const row = document.createElement('article');
                row.className = 'site-plan-day';
                const heading = document.createElement('h4');
                heading.textContent = day;
                const topic = document.createElement('strong');
                topic.textContent = assigned.join(' + ');
                const time = document.createElement('span');
                time.textContent = `${minutes} min total`;
                const activity = document.createElement('p');
                activity.textContent = assigned.length > 1
                    ? `Divide your time between ${assigned.length} subjects: recall a topic, practise a question, then review.`
                    : 'Recall a topic, practise a question, then review what you learned.';
                row.append(heading, topic, time, activity);
                container.append(row);
            });
            planner.querySelector('[data-plan-summary]').textContent = `${days.length} study days · ${subjects.length} subjects · ${minutes * days.length} minutes per week`;
            result.hidden = false;
            result.setAttribute('tabindex', '-1');
            result.focus({ preventScroll: true });
            result.scrollIntoView({ behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth', block: 'nearest' });
        });
        planner.querySelector('[data-plan-print]').addEventListener('click', () => window.print());
    }

    if (!('IntersectionObserver' in window)) return;
    const links = [...site.querySelectorAll('.site-header nav a[href]')];
    const sectionLinks = links.filter(link => new URL(link.href).pathname === location.pathname && new URL(link.href).hash);
    const sections = [...site.querySelectorAll('main section[id]')];
    const active = new Set();
    const observer = new IntersectionObserver(entries => {
        for (const entry of entries) {
            if (entry.isIntersecting) active.add(entry.target);
            else active.delete(entry.target);
        }
        const current = sections.find(section => active.has(section));
        for (const link of sectionLinks) {
            if (current && new URL(link.href).hash === '#' + current.id) link.setAttribute('aria-current', 'location');
            else link.removeAttribute('aria-current');
        }
    }, { rootMargin: '-15% 0px -45% 0px' });
    sections.forEach(section => observer.observe(section));
    // Animate on entry instead of hiding content beforehand. Content remains readable if
    // scripts fail, when printing, and during keyboard navigation.
    const motion = window.matchMedia('(prefers-reduced-motion: reduce)');
    const running = new Set();
    const reveal = new IntersectionObserver(entries => {
        for (const entry of entries) {
            if (!entry.isIntersecting) continue;
            const element = entry.target;
            reveal.unobserve(element);
            if (motion.matches || !element.animate) continue;
            const image = element.matches('.site-learning-photo, .site-editorial-image');
            const animation = element.animate([
                { opacity: 0, transform: image ? 'translateY(42px) scale(.94)' : 'translateY(44px)' },
                { opacity: 1, transform: 'translateY(0) scale(1)' }
            ], {
                duration: image ? 1050 : 800,
                delay: Number(element.dataset.motionOrder || 0) * 85,
                easing: 'cubic-bezier(.16,1,.3,1)', fill: 'backwards'
            });
            running.add(animation);
            const done = () => running.delete(animation);
            animation.addEventListener('finish', done, { once: true });
            animation.addEventListener('cancel', done, { once: true });
        }
    }, { threshold: 0, rootMargin: '0px 0px -30px 0px' });
    const targets = [...site.querySelectorAll('.site-heading, .site-learning-photo, .site-about, .site-panel, .site-info-card, .site-course-card, .site-directory-teacher, .site-resource, .site-info-cta, .site-class-list > li, .site-teachers > li, .site-points > li, .site-steps > li, .site-quotes > li, .site-results > li')];
    // Avoid nested animations; stagger neighbouring cards, never an entire long page.
    targets.filter(element => !targets.some(parent => parent !== element && parent.contains(element))).forEach(element => {
        element.dataset.motionOrder = [...element.parentElement.children].indexOf(element) % 3;
        reveal.observe(element);
    });

    const progress = document.createElement('div');
    progress.className = 'site-scroll-progress';
    progress.setAttribute('aria-hidden', 'true');
    site.append(progress);
    const header = site.querySelector('.site-header');
    const pictures = [...site.querySelectorAll('.site-main-photo > img, .site-editorial-image > img, .site-learning-photo > img')];
    let frame = 0;
    const updateScroll = () => {
        frame = 0;
        const max = document.documentElement.scrollHeight - window.innerHeight;
        progress.style.transform = `scaleX(${max > 0 ? Math.min(1, Math.max(0, window.scrollY / max)) : 0})`;
        header?.classList.toggle('site-header-scrolled', window.scrollY > 40);
        for (const picture of pictures) {
            if (motion.matches) { picture.style.removeProperty('translate'); continue; }
            const rect = picture.parentElement.getBoundingClientRect();
            if (rect.bottom < 0 || rect.top > window.innerHeight) continue;
            const offset = Math.max(-12, Math.min(12, (window.innerHeight / 2 - (rect.top + rect.height / 2)) * .035));
            picture.style.translate = `0 ${offset}px`;
        }
    };
    const scheduleScroll = () => { if (!frame) frame = requestAnimationFrame(updateScroll); };
    window.addEventListener('scroll', scheduleScroll, { passive: true });
    window.addEventListener('resize', scheduleScroll, { passive: true });
    window.addEventListener('pageshow', scheduleScroll);
    motion.addEventListener('change', () => {
        if (motion.matches) running.forEach(animation => animation.cancel());
        scheduleScroll();
    });
    // Focus and printing should never wait for an entrance animation to finish.
    site.addEventListener('focusin', () => running.forEach(animation => animation.finish()));
    window.addEventListener('beforeprint', () => running.forEach(animation => animation.finish()));
    updateScroll();
})();

// Highlights the card nearest the middle of the screen in the "how we teach" list. Without this script every card shows normally.
(() => {
  const cards = document.querySelectorAll('.bm-desk-list li');
  if (!cards.length || !('IntersectionObserver' in window)) return;
  const seen = new Set();
  const observer = new IntersectionObserver(entries => {
    entries.forEach(e => (e.isIntersecting ? seen.add(e.target) : seen.delete(e.target)));
    const first = [...cards].find(c => seen.has(c));
    cards.forEach(c => c.classList.toggle('is-on', c === first));
  }, { rootMargin: '-35% 0px -45% 0px' });
  cards.forEach(c => observer.observe(c));
})();

// Scroll reveals, stat count-up and the free-demo popup. All are extras: the page and the /enquire form work without them.
(() => {
  const site = document.querySelector('.site:not(.preview)');
  if (!site) return;
  const calm = matchMedia('(prefers-reduced-motion: reduce)').matches;

  if (!calm && 'IntersectionObserver' in window) {
    document.documentElement.classList.add('bm-js');
    const io = new IntersectionObserver(es => es.forEach(e => { if (e.isIntersecting) { e.target.classList.add('in'); io.unobserve(e.target); } }), { rootMargin: '0px 0px -8% 0px' });
    document.querySelectorAll('[data-reveal]').forEach(el => {
      const sibs = [...(el.parentElement?.children ?? [])].filter(c => c.hasAttribute('data-reveal'));
      el.style.setProperty('--i', Math.min(sibs.indexOf(el), 6));
      io.observe(el);
    });
    const counters = new IntersectionObserver(es => es.forEach(e => {
      if (!e.isIntersecting) return;
      counters.unobserve(e.target);
      const end = Number(e.target.dataset.count), t0 = performance.now();
      const tick = now => { const p = Math.min((now - t0) / 1100, 1); e.target.textContent = Math.round(end * (1 - Math.pow(1 - p, 3))); if (p < 1) requestAnimationFrame(tick); };
      requestAnimationFrame(tick);
    }));
    document.querySelectorAll('[data-count]').forEach(el => { if (el.dataset.count) counters.observe(el); });
  }

  const dialog = document.getElementById('bm-demo');
  if (!dialog || typeof dialog.showModal !== 'function') return;
  const form = dialog.querySelector('form');
  const status = dialog.querySelector('.bm-modal-status');
  const open = () => { if (!dialog.open) { status.hidden = true; dialog.showModal(); dialog.querySelector('input')?.focus(); } };
  document.addEventListener('click', e => {
    const trigger = e.target.closest('[data-bm-demo]');
    // Capture phase and stopImmediatePropagation: Blazor's own link handler would otherwise navigate to the plain form page first.
    if (trigger) { e.preventDefault(); e.stopImmediatePropagation(); open(); }
    if (e.target.closest('[data-bm-close]') || e.target === dialog) dialog.close();
  }, true);
  dialog.addEventListener('close', () => sessionStorage.setItem('bm-demo-seen', '1'));
  // One gentle prompt per visit, only after the visitor has had time to read, and never while they are typing elsewhere.
  if (!sessionStorage.getItem('bm-demo-seen') && !calm) {
    setTimeout(() => { if (!document.activeElement?.matches('input,textarea,select') && !document.querySelector('dialog[open]')) { sessionStorage.setItem('bm-demo-seen', '1'); open(); } }, 30000);
  }
  form.addEventListener('submit', async e => {
    e.preventDefault();
    const button = form.querySelector('.bm-modal-submit');
    button.disabled = true;
    status.hidden = true; status.classList.remove('ok');
    try {
      const response = await fetch(form.action, { method: 'POST', body: new FormData(form), redirect: 'follow' });
      if (response.ok && new URL(response.url).searchParams.get('sent') === '1') {
        status.textContent = 'Thank you! We will call you back soon.';
        status.classList.add('ok'); status.hidden = false;
        form.reset();
        setTimeout(() => dialog.close(), 2800);
      } else {
        status.textContent = 'We could not send that just now. Please check the details or try again in a moment.';
        status.hidden = false;
      }
    } catch { status.textContent = 'No connection. Please try again.'; status.hidden = false; }
    button.disabled = false;
  });
})();

// Extra motion on the BellMates pages: tiles, rows and photos rise in one after another, and the hero photo leans toward the pointer.
(() => {
  const site = document.querySelector('.site:not(.preview)');
  if (!site || matchMedia('(prefers-reduced-motion: reduce)').matches || !('IntersectionObserver' in window)) return;
  const io = new IntersectionObserver(es => es.forEach(e => { if (e.isIntersecting) { e.target.classList.add('bm-in'); io.unobserve(e.target); } }), { rootMargin: '0px 0px -6% 0px' });
  const groups = ['.bm-bento > li', '.site-class-list > li', '.site-teachers > li', '.site-steps > li', '.bm-rows > li', '.site-chapters > li', '.site-chips > li', '.site-quotes > li', '.site-directory-grid > *'];
  groups.forEach(sel => site.querySelectorAll(sel).forEach((el, i) => { el.style.setProperty('--bm-o', i % 5); el.style.opacity = '0'; io.observe(el); el.addEventListener('animationend', () => { el.style.opacity = ''; }, { once: true }); }));
  const art = site.querySelector('.bm-photo, .bm-art-card');
  if (art && matchMedia('(pointer: fine)').matches) {
    const hero = art.closest('.bm-hero');
    hero?.addEventListener('pointermove', e => {
      const r = hero.getBoundingClientRect();
      const x = (e.clientX - r.left) / r.width - .5, y = (e.clientY - r.top) / r.height - .5;
      art.style.transform = `rotate(${2 + x * 3}deg) translate(${x * 10}px, ${y * 8}px)`;
    });
    hero?.addEventListener('pointerleave', () => { art.style.transform = ''; });
    art.classList.add('bm-tilt');
  }
})();
