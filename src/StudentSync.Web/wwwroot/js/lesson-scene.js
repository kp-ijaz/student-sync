// Local meshes for the tuition hero. The poster is also the fallback for reduced motion,
// WebGL context loss, print and the server-rendered website editor.
(() => {
    const canvas = document.querySelector('.site:not(.preview) .bm-models');
    if (!canvas) return;
    const hero = canvas.closest('.bm-home');
    const toggle = hero.querySelector('.bm-pause');
    const reduce = matchMedia('(prefers-reduced-motion: reduce)');
    const {sin, cos, PI, hypot} = Math;
    const unit = v => v.map(n => n / (hypot(...v) || 1));
    const add = (v, w) => v.map((n, i) => n + w[i]);
    const cross = ([x,y,z], [a,b,c]) => [y*c-z*b, z*a-x*c, x*b-y*a];
    const rotate = ([x,y,z], [a,b,c]) => {
        const u = x*cos(b)+z*sin(b), v = z*cos(b)-x*sin(b);
        const w = y*cos(a)-v*sin(a);
        return [u*cos(c)-w*sin(c), u*sin(c)+w*cos(c), v*cos(a)+y*sin(a)];
    };

    // Interleaved position, normal and albedo. Each model is one draw call.
    function models() {
        const groups = [];
        let points = [], faces = [];
        function finish() {
            groups.push({points:new Float32Array(points), faces:new Uint16Array(faces)});
            points = []; faces = [];
        }
        function surface(cols, rows, color, sample) {
            const rgb = color.match(/../g).map(h => parseInt(h,16)/255);
            const base = points.length/9;
            for (let j=0; j<=rows; j++) {
                for (let i=0; i<=cols; i++) {
                    const [pos, normal] = sample(i,j);
                    points.push(...pos, ...normal, ...rgb);
                    if (i === cols || j === rows) continue;
                    const a = base+j*(cols+1)+i, b = a+cols+1;
                    faces.push(a,b,a+1, b,b+1,a+1);
                }
            }
        }
        // Project the edges of a box onto rounded corners. Broad faces stay flat.
        function box(size, center, radius, color, yaw) {
            const half = size.map(n => n/2), angle = [0,yaw,0];
            const axis = half.map(r => [-r, radius-r, r-radius, r]);
            for (let k=0; k<3; k++) for (const sign of [-1,1]) {
                const u=(k+1)%3, v=(k+2)%3;
                surface(3,3,color,(i,j) => {
                    const p=[];
                    p[k]=sign*half[k]; p[u]=axis[u][i]; p[v]=axis[v][j];
                    const inner = p.map((a,l) => Math.max(radius-half[l], Math.min(half[l]-radius, a)));
                    const normal = unit(p.map((n,l) => n-inner[l]));
                    const edge = inner.map((n,l) => n+normal[l]*radius);
                    return [rotate(add(edge,center),angle),rotate(normal,angle)];
                });
            }
        }
        // Turn the given profile around an arbitrary axis. The pencil and bonds use
        // the same primitive, with separate normals along each hard material edge.
        function tube(origin, axis, profile, color, sides=24) {
            const up=unit(axis), left=unit(cross(up,Math.abs(up[2])<.9?[0,0,1]:[1,0,0]));
            const out=cross(left,up);
            for (let j=1; j<profile.length; j++) {
                const [y0,r0]=profile[j-1], [y1,r1]=profile[j];
                surface(sides,1,color,(i,row) => {
                    const a=i*2*PI/sides;
                    const dir=left.map((n,l) => n*cos(a)+out[l]*sin(a));
                    const p=dir.map((n,l) => origin[l]+n*(row?r1:r0)+up[l]*(row?y1:y0));
                    return [p,unit(dir.map((n,l) => n*(y1-y0)-up[l]*(r1-r0)))];
                });
            }
        }
        function sphere(center,r,color) {
            surface(24,16,color,(i,j) => {
                const a=i*PI/12,b=j*PI/16;
                const normal=[sin(b)*cos(a),cos(b),sin(b)*sin(a)];
                return [center.map((n,k) => n+r*normal[k]),normal];
            });
        }

        // Three clothbound books with page blocks, foil bands and a ribbon.
        ['156791','ffa832','15c6b0'].forEach((cover,i) => {
            const yaw=[-.12,.17,-.08][i], y=(i-1)*18;
            box([93,13,67],[1,y,0],1.6,'fff2d6',yaw);
            for (const side of [-1,1]) box([101,2.8,72],[0,y+side*7.4,0],1.2,cover,yaw);
            box([8,17.6,72],[-47,y,0],3.8,cover,yaw);
            for (const z of [-25,23]) box([8.4,17.9,2.3],[-47,y,z],1,'ffcf74',yaw);
            if (i===2) {
                box([55,.75,2.1],[4,y+8.9,17],.32,'ffda82',yaw);
                box([31,.75,1.6],[4,y+8.9,12],.32,'ffda82',yaw);
                box([10,1,16],[23,y,40],.45,'ff7650',yaw);
            }
        });
        finish();

        const pencil = (profile,color,n) => tube([0,0,0],[0,1,0],profile,color,n);
        pencil([[-81,0],[-72,3.6]],'24375a');
        pencil([[-72,3.6],[-52,11]],'ffe0a1');
        pencil([[-52,11],[-51,11.5],[47,11.5]],'ffb121',12);
        pencil([[47,11.5],[49,12],[63,12],[64,11]],'88ded6');
        for (const y of [50,54,60]) pencil([[y,12],[y+.6,12.6],[y+1.4,12]],'f9fffb');
        pencil([[64,11],[75,11],[78,10],[80,7],[80,0]],'ff806c');
        finish();

        const bonds = [[-33,27,-9],[37,16,7],[-6,-39,12],[9,-2,-40]];
        for (const dir of bonds) {
            tube([0,0,0],dir,[[0,3.7],[hypot(...dir),3.7]],'baf3ee',12);
            sphere(dir,11.8,'27dcca');
        }
        sphere([0,0,0],18,'ffb53b');
        finish();
        return groups;
    }

    // Positions in a 594 × 550 view, with the portrait centred behind the props.
    function poses(t, x, y, scroll) {
        return [
            [[-184+x*12,155+9*sin(t)+y*10+scroll*48], [.53+.11*cos(t)+y*.17,.55+.29*sin(t*.74)+x*.36,-.14+.09*sin(t)]],
            [[205+x*10,177+7*sin(t+.7)-y*9+scroll*22], [.28*cos(t*.85)+y*.32,t*.38,-.61+.13*sin(t)+x*.25]],
            [[-225-x*12,-73+12*sin(t+.4)+y*14+scroll*70], [.23+y*.65,t*.56+x*.8,.24*cos(t*.75)+scroll*.95]]
        ];
    }

    function renderer(gl) {
        const program=gl.createProgram();
        function attach(type, source) {
            const shader=gl.createShader(type);
            gl.shaderSource(shader,source);
            gl.compileShader(shader);
            gl.attachShader(program,shader);
            gl.deleteShader(shader);
        }
        attach(gl.VERTEX_SHADER, `
            attribute vec3 position, normal, color;
            uniform mat3 turn;
            uniform vec2 offset;
            varying mediump vec3 N, base;
            void main(){
                vec3 p=turn*position;
                gl_Position=vec4((p.xy+offset)/vec2(297.,275.),-p.z/150.,1.);
                N=turn*normal;
                base=color;
            }`);
        attach(gl.FRAGMENT_SHADER, `
            precision mediump float;
            varying mediump vec3 N, base;
            void main(){
                vec3 n=normalize(N);
                float light=max(0.,dot(n,normalize(vec3(-.5,.8,.62))));
                float gloss=pow(max(0.,dot(n,normalize(vec3(-.35,.48,1.)))),25.);
                float rim=pow(1.-clamp(n.z,0.,1.),3.);
                vec3 paint=base*(.61+.51*light+.09*n.y);
                gl_FragColor=vec4(paint+vec3(.4*gloss)+vec3(.13,.29,.3)*rim,1.);
            }`);
        gl.linkProgram(program);
        if (!gl.getProgramParameter(program,gl.LINK_STATUS)) return null;
        gl.useProgram(program);
        gl.enable(gl.DEPTH_TEST);
        const turn=gl.getUniformLocation(program,'turn'), offset=gl.getUniformLocation(program,'offset');
        const attrs=['position','normal','color'].map(name => gl.getAttribLocation(program,name));
        attrs.forEach(index => gl.enableVertexAttribArray(index));
        const buffer = (target,data) => {
            const id=gl.createBuffer();
            gl.bindBuffer(target,id);
            gl.bufferData(target,data,gl.STATIC_DRAW);
            return id;
        };
        const meshes=models().map(({points,faces}) => ({
            vertex:buffer(gl.ARRAY_BUFFER,points), index:buffer(gl.ELEMENT_ARRAY_BUFFER,faces), count:faces.length
        }));
        return poses => {
            gl.viewport(0,0,canvas.width,canvas.height);
            gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
            poses.forEach(([center,angle],i) => {
                const mesh=meshes[i];
                gl.bindBuffer(gl.ARRAY_BUFFER,mesh.vertex);
                gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER,mesh.index);
                attrs.forEach((attr,k) => gl.vertexAttribPointer(attr,3,gl.FLOAT,false,36,12*k));
                gl.uniformMatrix3fv(turn,false,[[1,0,0],[0,1,0],[0,0,1]].flatMap(v=>rotate(v,angle)));
                gl.uniform2fv(offset,center);
                gl.drawElements(gl.TRIANGLES,mesh.count,gl.UNSIGNED_SHORT,0);
            });
        };
    }

    let draw, frame=0, last=0, time=0, visible=false, paused=false;
    let x=0, y=0, aimX=0, aimY=0, progress=0;
    const poster=hero.querySelector('.bm-poster');
    function render(now) {
        frame=0;
        if (last && now-last<31) { frame=requestAnimationFrame(render); return; }
        if (last) time+=Math.min(65,now-last)*.001;
        last=now;
        x+=(aimX-x)*.12; y+=(aimY-y)*.12;
        draw(poses(time,x,y,progress));
        if (canvas.hidden) {
            poster.hidden=true;
            canvas.hidden=false;
        }
        frame=requestAnimationFrame(render);
    }
    function sync() {
        cancelAnimationFrame(frame);
        frame=last=0;
        if (reduce.matches || !draw) {
            canvas.hidden=toggle.hidden=true;
            poster.hidden=false;
            return;
        }
        toggle.hidden=false;
        if (visible && !document.hidden && !paused && !hero.closest('.site').querySelector('dialog[open]'))
            frame=requestAnimationFrame(render);
    }
    function resize() {
        const width=Math.min(1188,Math.round(poster.parentElement.clientWidth*1.1*Math.min(devicePixelRatio,2)));
        if (!width) return;
        canvas.width=width;
        canvas.height=Math.round(width*550/594);
        if (paused && draw && !reduce.matches) draw(poses(time,x,y,progress));
    }
    function init() {
        if (!reduce.matches && !draw) {
            const gl=canvas.getContext('webgl',{alpha:true,antialias:true,powerPreference:'low-power'});
            if (gl) draw=renderer(gl);
            resize();
        }
        sync();
    }
    canvas.addEventListener('webglcontextlost', event => {
        event.preventDefault();
        draw=null;
        sync();
    });
    canvas.addEventListener('webglcontextrestored',init);
    toggle.addEventListener('click',() => {
        paused=!paused;
        toggle.setAttribute('aria-label',paused?'Play 3D animation':'Pause 3D animation');
        toggle.classList.toggle('paused',paused);
        sync();
    });
    hero.addEventListener('pointermove',event => {
        if (event.pointerType==='touch' || paused || reduce.matches) return;
        const rect=hero.getBoundingClientRect();
        aimX=(event.clientX-rect.left)/rect.width*2-1;
        aimY=1-(event.clientY-rect.top)/rect.height*2;
    },{passive:true});
    hero.addEventListener('pointerleave',() => { aimX=aimY=0; });
    window.addEventListener('scroll',() => {
        if (visible && !paused && !reduce.matches) progress=Math.min(1,scrollY/hero.offsetHeight);
    },{passive:true});
    if ('IntersectionObserver' in window) {
        new IntersectionObserver(([entry]) => { visible=entry.isIntersecting; sync(); }).observe(hero);
    } else visible=true;
    window.addEventListener('resize',resize);
    document.addEventListener('visibilitychange',sync);
    const dialogs=new MutationObserver(sync);
    hero.closest('.site').querySelectorAll('dialog').forEach(dialog => dialogs.observe(dialog,{attributes:true,attributeFilter:['open']}));
    reduce.addEventListener('change',init);
    init();
})();
