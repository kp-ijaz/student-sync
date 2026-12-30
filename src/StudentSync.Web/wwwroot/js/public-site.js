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

    const lesson = site.querySelector('#sample-lesson');
    const sample = site.querySelector('.bm-sample');
    if (sample && lesson && typeof lesson.showModal === 'function') {
        const sideLength = lesson.querySelector('[data-length]');
        const options = [...lesson.querySelectorAll('[data-answer]')];
        const feedback = lesson.querySelector('.bm-working');
        const question = feedback.textContent;
        const finish = lesson.querySelector('.bm-practice [data-lesson-close]');
        const figure = lesson.querySelector('.bm-board > svg');
        const description = figure.getAttribute('aria-label');
        sample.hidden = false;
        site.querySelector('.bm-live').hidden = true;
        sample.addEventListener('click', () => {
            lesson.classList.remove('solved');
            finish.hidden = true;
            feedback.textContent = question;
            figure.setAttribute('aria-label', description);
            sideLength.textContent = '?';
            options.forEach(option => {
                option.disabled = false;
                option.removeAttribute('aria-invalid');
                option.classList.remove('is-correct');
            });
            lesson.showModal();
            lesson.scrollTop = 0;
        });
        lesson.addEventListener('click', event => {
            if (event.target.closest('[data-lesson-close]') || event.target === lesson) {
                lesson.close();
                return;
            }
            const choice = event.target.closest('[data-answer]');
            if (!choice || choice.disabled) return;
            const answer = Number(choice.dataset.answer);
            if (answer !== 5) {
                choice.setAttribute('aria-invalid', 'true');
                feedback.textContent = answer === 7
                    ? '7 is the sum of the two sides. Try a number that gives 25 when multiplied by itself.'
                    : '25 is the square of the length. Which number times itself equals 25?';
                return;
            }
            sideLength.textContent = '5 cm';
            figure.setAttribute('aria-label', 'A right triangle with sides of 3, 4 and 5 centimetres.');
            feedback.textContent = 'Exactly! 5 × 5 = 25, so the longest side is 5 cm.';
            lesson.classList.add('solved');
            choice.classList.add('is-correct');
            finish.hidden = false;
            finish.focus();
            options.forEach(option => {
                option.removeAttribute('aria-invalid');
                option.disabled = true;
            });
        });
    }

    // The radios switch views without script. Expand the selected screen in a native dialog.
    const tour = site.querySelector('.bm-tour');
    const zoom = tour?.querySelector('#platform-zoom');
    if (tour) {
        const pager = tour.querySelector('.bm-stage-nav');
        const screens = [...tour.querySelectorAll('input[name="platform-screen"]')];
        const status = tour.querySelector('[data-tour-status]');
        pager.hidden = false;
        for (const button of pager.querySelectorAll('[data-move]')) {
            button.addEventListener('click', () => {
                const current = screens.findIndex(input => input.checked);
                const next = (current + Number(button.dataset.move) + screens.length) % screens.length;
                const screen = screens[next];
                screen.checked = true;
                status.textContent = screen.labels[0].textContent.trim() + ', ' + (next + 1) + ' of ' + screens.length;
            });
        }
    }
    if (zoom && typeof zoom.showModal === 'function') {
        const viewport = zoom.querySelector('.bm-screen');
        const title = zoom.querySelector('h3');
        const counter = zoom.querySelector('.bm-tour-nav span');
        const pan = zoom.querySelector('.bm-pan');
        const magnify = zoom.querySelector('.bm-magnify');
        let gallery, index, opened, start;
        function setZoom(expanded) {
            pan.classList.toggle('expanded', expanded);
            pan.scrollLeft = pan.scrollTop = 0;
            magnify.textContent = expanded ? 'Fit view' : 'Zoom in';
            start = null;
        }
        magnify.addEventListener('click', () => setZoom(!pan.classList.contains('expanded')));
        function slide(step) {
            setZoom(false);
            index = (index + step + gallery.length) % gallery.length;
            const device = gallery[index];
            const image = device.querySelector('img').cloneNode();
            image.loading = 'eager';
            viewport.style.setProperty('--slide-from', (step * 32) + 'px');
            viewport.replaceChildren(image);
            title.textContent = device.querySelector('.bm-zoom').dataset.title;
            counter.textContent = (index + 1) + ' / ' + gallery.length;
            // The page behind follows the screenshot being looked at, so it is already right when the dialog closes
            // (the dialog's close event arrives a moment after it has gone).
            tour.querySelector('input[aria-controls="' + device.closest('figure').id + '"]').checked = true;
        }
        for (const button of tour.querySelectorAll('.bm-zoom')) {
            button.hidden = false;
            button.addEventListener('click', () => {
                const device = button.closest('.bm-device');
                const type = device.classList.contains('mobile') ? 'mobile' : 'desktop';
                gallery = [...tour.querySelectorAll('.bm-device.' + type)];
                index = opened = gallery.indexOf(device);
                viewport.className = 'bm-screen ' + type;
                slide(0);
                zoom.showModal();
            });
        }
        for (const button of zoom.querySelectorAll('[data-step]')) {
            button.addEventListener('click', () => slide(Number(button.dataset.step)));
        }
        zoom.addEventListener('keydown', event => {
            if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
                event.preventDefault();
                slide(event.key === 'ArrowLeft' ? -1 : 1);
            }
        });
        viewport.addEventListener('pointerdown', event => {
            start = !pan.classList.contains('expanded') && event.isPrimary && event.pointerType === 'touch' ? event : null;
        });
        viewport.addEventListener('pointercancel', () => { start = null; });
        viewport.addEventListener('pointerup', event => {
            if (!start || start.pointerId !== event.pointerId) return;
            const dx = event.clientX - start.clientX;
            const dy = event.clientY - start.clientY;
            start = null;
            if (Math.abs(dx) > Math.max(40, Math.abs(dy))) slide(dx > 0 ? -1 : 1);
        });
        zoom.querySelector('.bm-tour-close').addEventListener('click', () => zoom.close());
        zoom.addEventListener('click', event => { if (event.target === zoom) zoom.close(); });
        zoom.addEventListener('close', () => {
            viewport.replaceChildren();
            // Closing returns focus to the button that opened the dialog; after stepping, that screen is no longer shown.
            if (index !== opened) gallery[index].querySelector('button').focus({ preventScroll: true });
        });
    }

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
        // The plan is kept on this device only (never sent anywhere), so it is still here on the next visit.
        const storeKey = 'study-plan';
        const stored = { read() { try { return JSON.parse(localStorage.getItem(storeKey)); } catch { return null; } },
            write(v) { try { v ? localStorage.setItem(storeKey, JSON.stringify(v)) : localStorage.removeItem(storeKey); } catch { /* storage is off: the plan simply is not kept */ } } };
        const build = restoring => {
            const data = new FormData(form);
            const subjects = [...new Set(String(data.get('subjects')).split(',').map(s => s.trim()).filter(Boolean))];
            const days = data.getAll('day');
            if (!subjects.length || subjects.length > 5 || !days.length) {
                if (restoring) return;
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
            if (restoring) return;
            stored.write({ subjects: subjects.join(', '), days, minutes });
            result.setAttribute('tabindex', '-1');
            result.focus({ preventScroll: true });
            result.scrollIntoView({ behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth', block: 'start' });
        };
        form.addEventListener('submit', event => { event.preventDefault(); build(false); });
        planner.querySelector('[data-plan-print]').addEventListener('click', () => window.print());
        planner.querySelector('[data-plan-clear]').addEventListener('click', () => {
            stored.write(null);
            form.reset();
            result.hidden = true;
            error.textContent = '';
            subjectsInput.focus();
        });
        const saved = stored.read();
        if (saved && typeof saved.subjects === 'string' && Array.isArray(saved.days)) {
            subjectsInput.value = saved.subjects.slice(0, 200);
            form.querySelectorAll('[name="day"]').forEach(box => { box.checked = saved.days.includes(box.value); });
            const minutes = form.elements.namedItem('minutes');
            if ([...minutes.options].some(o => o.value === String(saved.minutes))) minutes.value = String(saved.minutes);
            build(true);
        }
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
    const entrance = element => {
        if (element.matches('.site-class-list > li')) return { transform:'perspective(950px) translateY(32px) rotateX(9deg) scale(.97)' };
        if (element.matches('.site-teachers > li, .bm-tile')) return { transform:'translateX(24px) scale(.98)' };
        if (element.matches('.site-learning-photo, .site-editorial-image, .site-about')) return { clipPath:'inset(0 0 100% 0 round 26px)' };
        if (element.matches('.site-steps > li')) return { transform:'translateY(16px) scale(.93)' };
        if (element.matches('.site-panel')) return { transform:'scale(.94)' };
        return { transform:'translateY(20px)' };
    };
    const compact = matchMedia('(max-width:800px)');
    const reveal = new IntersectionObserver(entries => {
        for (const entry of entries) {
            if (!entry.isIntersecting) continue;
            const element = entry.target;
            reveal.unobserve(element);
            if (motion.matches || !element.animate) continue;
            const start = entrance(element);
            const animation = element.animate([
                { opacity: 0, ...start },
                start.clipPath ? { opacity:1, clipPath:'inset(0 0 0 0 round 26px)' } : { opacity:1, transform:'none' }
            ], {
                duration: compact.matches ? 410 : start.clipPath ? 970 : 720,
                delay: Number(element.dataset.motionOrder || 0) * (compact.matches ? 35 : 70),
                easing: 'cubic-bezier(.16,1,.3,1)', fill: 'backwards'
            });
            running.add(animation);
            const done = () => running.delete(animation);
            animation.addEventListener('finish', done, { once: true });
            animation.addEventListener('cancel', done, { once: true });
        }
    }, { threshold: 0, rootMargin: '0px 0px -30px 0px' });
    const targets = [...site.querySelectorAll('.site-heading, .bm-call-intro, .bm-call-form, .bm-benefits li, .bm-tour-layout, .site-faq-list details, .bm-desk-intro, .bm-bento > li, .bm-rows > li, .site-learning-photo, .site-about, .site-panel, .site-info-card, .site-course-card, .site-directory-teacher, .site-resource, .site-info-cta, .site-class-list > li, .site-teachers > li, .site-points > li, .site-steps > li, .site-quotes > li, .site-results > li')];
    // Avoid nested animations; stagger neighbouring cards, never an entire long page.
    targets.filter(element => !targets.some(parent => parent !== element && parent.contains(element))).forEach(element => {
        element.dataset.motionOrder = [...element.parentElement.children].indexOf(element) % 3;
        reveal.observe(element);
    });

    // Reuse the same reveal on every grade change, including when returning to a grade.
    catalogue?.addEventListener('change', event => {
        if (!event.target.matches('input[name="site-grade"]')) return;
        for (const card of catalogue.querySelectorAll('input:checked + label + ul > li')) {
            reveal.unobserve(card);
            reveal.observe(card);
        }
    });

    const progress = document.createElement('div');
    progress.className = 'site-scroll-progress';
    progress.setAttribute('aria-hidden', 'true');
    site.append(progress);
    const header = site.querySelector('.site-header');
    const pictures = [...site.querySelectorAll('.site-main-photo > img, .site-editorial-image > img, .site-learning-photo > img')];
    const home = site.querySelector('.bm-home');
    const journey = site.querySelector('.bm-journey');
    const route = journey?.querySelector('.bm-trace');
    const plane = journey?.querySelector('.bm-plane');
    const routeLength = route?.getTotalLength();
    const features = [...site.querySelectorAll('.bm-tile')];
    const steps = [...site.querySelectorAll('.bm-start .site-steps li')];
    const clamp = n => Math.max(0, Math.min(1,n));
    let currentFeature = null;
    let lastTravel = -1;
    function updateJourney() {
        if (!routeLength || !features.length) return;
        const first = features[0].getBoundingClientRect();
        const last = features.at(-1).getBoundingClientRect();
        const height = window.innerHeight;
        if (!motion.matches && (first.top > height || last.bottom < 0)) return;

        // On a phone the drawing scrolls away above the cards. Trace it while visible.
        const compactLayout = site.clientWidth <= 900;
        const travel = motion.matches ? 1 : compactLayout
            ? clamp((height - journey.getBoundingClientRect().top) / (height * .45))
            : clamp((height * .65 - first.top) / Math.max(1, last.bottom - first.top - height * .22));
        if (travel !== lastTravel) {
            lastTravel = travel;
            const distance = travel * routeLength;
            const p = route.getPointAtLength(distance);
            const before = route.getPointAtLength(Math.max(0, distance - 1));
            const after = route.getPointAtLength(Math.min(routeLength, distance + 1));
            const angle = Math.atan2(after.y-before.y,after.x-before.x)*180/Math.PI;
            journey.style.setProperty('--journey', travel);
            plane.setAttribute('transform', 'translate(' + p.x + ' ' + p.y + ') rotate(' + angle + ')');
        }
        let nearest = null;
        let distance = Infinity;
        if (!motion.matches) {
            for (const card of features) {
                const bounds = card.getBoundingClientRect();
                const d = Math.abs(bounds.top + bounds.height/2 - height*.51);
                if (d < distance) { nearest = card; distance = d; }
            }
        }
        if (currentFeature !== nearest) {
            currentFeature?.classList.remove('active');
            nearest?.classList.add('active');
            currentFeature = nearest;
        }
    }
    function updateLanding() {
        if (!home) return;
        home.style.setProperty('--hero-exit', motion.matches ? 0 : clamp(window.scrollY / home.offsetHeight));
        updateJourney();
        const vertical = site.clientWidth <= 1030;
        steps.forEach((step, index) => {
            const rect = step.getBoundingClientRect();
            const next = steps[index + 1];
            if (!next) return;
            // Don't draw a horizontal connector over the end of a wrapped row.
            const wrapped = !vertical && next.offsetTop !== step.offsetTop;
            const position = (window.innerHeight * .85 - rect.top) / (vertical ? rect.height : 190);
            const progress = vertical ? position : position * (steps.length - 1) - index;
            step.style.setProperty('--step', wrapped ? 0 : motion.matches ? 1 : clamp(progress));
        });
    }
    let frame = 0;
    const updateScroll = () => {
        frame = 0;
        const max = document.documentElement.scrollHeight - window.innerHeight;
        progress.style.transform = `scaleX(${max > 0 ? Math.min(1, Math.max(0, window.scrollY / max)) : 0})`;
        header?.classList.toggle('site-header-scrolled', window.scrollY > 40);
        updateLanding();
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
    if (home && 'ResizeObserver' in window) new ResizeObserver(scheduleScroll).observe(site);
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

// Stat count-up and the free-demo popup. All are extras: the page and the /enquire form work without them.
(() => {
  const site = document.querySelector('.site:not(.preview)');
  if (!site) return;
  const calm = matchMedia('(prefers-reduced-motion: reduce)').matches;

  if (!calm && 'IntersectionObserver' in window) {
    const counters = new IntersectionObserver(es => es.forEach(e => {
      if (!e.isIntersecting) return;
      counters.unobserve(e.target);
      const end = Number(e.target.dataset.count), t0 = performance.now();
      const tick = now => { const p = Math.min((now - t0) / 1100, 1); e.target.textContent = Math.round(end * (1 - Math.pow(1 - p, 3))); if (p < 1) requestAnimationFrame(tick); };
      requestAnimationFrame(tick);
    }));
    document.querySelectorAll('[data-count]').forEach(el => { if (el.dataset.count) counters.observe(el); });
  }

  // Keep the normal POST as the fallback for both enquiries. Only the form itself
  // is sent, including its antiforgery token. Never put contact details in a URL.
  const callback = site.querySelector('#callback-form');
  if (callback) {
    for (const link of site.querySelectorAll('[data-callback-link]')) {
      link.addEventListener('click', event => {
        if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        const target = callback.querySelector('.bm-call-success:not([hidden])') || callback.querySelector('#callback-h');
        target.focus({preventScroll:true});
        callback.scrollIntoView({block:'start'});
      });
    }
  }

  // Phones: the bottom action bar appears once the first buttons are out of view and steps aside for the forms.
  const stick = site.querySelector('[data-bm-stick]');
  const firstActions = site.querySelector('.bm-home .site-actions');
  if (stick && firstActions && 'IntersectionObserver' in window) {
    const inView = new Set();
    const watched = [firstActions, ...site.querySelectorAll('#callback-form, .site-footer')];
    const watcher = new IntersectionObserver(entries => {
      for (const entry of entries) entry.isIntersecting ? inView.add(entry.target) : inView.delete(entry.target);
      stick.hidden = inView.size > 0;
    });
    watched.forEach(el => watcher.observe(el));
  }

  const dialog = document.getElementById('bm-demo');
  const messages = {
    studentName: 'Please enter the student’s name.',
    phone: 'Enter a phone number with at least six digits, including your country code.',
    gradeLevelId: 'Please choose a class from the list or leave it blank.',
    busy: 'We couldn’t accept your request just now. Please try again later or contact the centre directly.',
    closed: 'Online enquiries are closed. Please contact the centre directly.'
  };

  async function sendEnquiry(form) {
    const response = await fetch(form.action, { method:'POST', body:new FormData(form), redirect:'follow' });
    const params = new URL(response.url).searchParams;
    if (response.ok && params.get('sent') === '1') return null;
    if (response.status === 400) return 'Please refresh this page and try again.';
    return messages[params.get('error')] || 'We couldn’t confirm your request. Please check the details and try again.';
  }

  for (const form of site.querySelectorAll('form[data-enquiry]')) {
    const submit = form.querySelector('.bm-modal-submit');
    const status = form.querySelector('.bm-modal-status');
    const student = form.elements.namedItem('studentName');
    const phone = form.elements.namedItem('phone');
    const success = form.querySelector('.bm-call-success');
    const fields = form.querySelector('.bm-call-content');
    const resetError = () => {
      student.setCustomValidity('');
      phone.setCustomValidity('');
      status.hidden = true;
    };
    form.addEventListener('input', resetError);
    form.querySelector('[data-new-enquiry]')?.addEventListener('click', () => {
      success.hidden = true;
      fields.hidden = false;
      student.focus();
    });
    form.addEventListener('submit', async event => {
      event.preventDefault();
      if (submit.disabled) return;
      resetError();
      if (!student.value.trim()) student.setCustomValidity(messages.studentName);
      if (!/^[+\d ()-]+$/.test(phone.value.trim()) || phone.value.replace(/\D/g,'').length < 6)
        phone.setCustomValidity(messages.phone);
      if (!form.reportValidity()) return;

      submit.disabled = true;
      submit.setAttribute('aria-busy','true');
      status.classList.remove('ok');
      let error;
      try {
        error = await sendEnquiry(form);
      } catch {
        error = 'We couldn’t confirm your request. Check your connection and try again.';
      }
      submit.removeAttribute('aria-busy');
      submit.disabled = false;
      if (error) {
        status.textContent = error;
        status.hidden = false;
        status.scrollIntoView({block:'nearest'});
        return;
      }
      form.reset();
      if (success) {
        fields.hidden = true;
        success.hidden = false;
        success.focus({preventScroll:true});
        form.scrollIntoView({block:'start'});
      } else if (dialog?.open) {
        status.textContent = 'Thank you! We’ll call you to arrange your demo.';
        status.classList.add('ok');
        status.hidden = false;
        const close = setTimeout(() => dialog.close(), 2800);
        dialog.addEventListener('close', () => clearTimeout(close), {once:true});
      }
    });
  }

  if (!dialog || typeof dialog.showModal !== 'function') return;
  const status = dialog.querySelector('.bm-modal-status');
  const open = () => { if (!dialog.open) { status.hidden = true; dialog.showModal(); dialog.querySelector('[name=studentName]')?.focus(); } };
  document.addEventListener('click', e => {
    const trigger = e.target.closest('[data-bm-demo]');
    // Capture phase and stopImmediatePropagation: Blazor's own link handler would otherwise navigate to the plain form page first.
    if (trigger) {
      if (e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
      e.preventDefault();
      e.stopImmediatePropagation();
      site.querySelector('.site-menu[open]')?.removeAttribute('open');
      open();
    }
    if (e.target.closest('[data-bm-close]') || e.target === dialog) dialog.close();
  }, true);
})();
