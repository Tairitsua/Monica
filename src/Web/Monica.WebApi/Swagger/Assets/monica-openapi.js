/* Offline explorer for Monica-produced OpenAPI 3.0 documents. */
(() => {
    'use strict';
    const root = document.documentElement;
    const app = document.getElementById('monica-openapi');
    if (!app) return;
    const readConfig = id => JSON.parse(document.getElementById(id)?.textContent || '{}');
    const config = readConfig('mo-openapi-config');
    const theme = readConfig('mo-swagger-config');
    const labels = {
        navigation: 'Application destinations', switchToLight: 'Switch to light mode', switchToDark: 'Switch to dark mode',
        light: 'Light', dark: 'Dark', document: 'API document', search: 'Search operations', authorize: 'Authorize',
        authorized: 'Authorized', close: 'Close', copy: 'Copy to clipboard', copied: 'Copied',
        copyUnavailable: 'Clipboard unavailable; select the text to copy.', rawJson: 'Raw JSON', baseUrl: 'Request base URL',
        operations: 'Operations', expandAll: 'Expand all', collapseAll: 'Collapse all', noMatches: 'No matching operations.',
        loading: 'Loading document…', loadFailed: 'Unable to load document.', invalidUrl: 'Invalid HTTP(S) URL.',
        defaultTag: 'default', deprecated: 'Deprecated', secured: 'Secured', docOnly: 'Documentation only',
        signalrDocOnly: 'SignalR · Doc only', docOnlyMessage: 'This operation describes a contract and is not an HTTP endpoint.',
        signalrMessage: 'Invoke the hub through SignalR with positional arguments, not an HTTP POST.',
        operationId: 'Operation ID', parameters: 'Parameters', name: 'Name', location: 'Location', type: 'Type',
        description: 'Description', value: 'Value', required: 'Required', optional: 'Optional', defaultValue: 'Default',
        cookieReadOnly: 'Cookie parameters are read-only; browser fetch cannot set the Cookie header.',
        headerReadOnly: 'This header is controlled by the browser.', requestBody: 'Request body', mediaType: 'Media type',
        sample: 'JSON sample', schema: 'Schema', responses: 'Responses', tryIt: 'Try it out', execute: 'Execute',
        cancel: 'Cancel', format: 'Format', reset: 'Reset', copyCurl: 'Copy curl', requestPreview: 'Request preview',
        requiredValue: 'Required value is missing:', invalidJson: 'Invalid JSON:', running: 'Sending request…',
        cancelled: 'Request cancelled.', networkError: 'Request failed (network, CORS, or redirect):',
        responseHeaders: 'Response headers', responseBody: 'Response body', duration: 'Duration', copyBody: 'Copy body',
        download: 'Download response', schemas: 'Schemas', searchSchemas: 'Search schemas', recursive: 'Recursive reference',
        nullable: 'Nullable', additionalProperties: 'Additional properties', enumValues: 'Allowed values',
        onePerLine: 'One value per line', noCredentials: 'No supported security schemes in this document.',
        requestOrigin: 'Request origin', token: 'Bearer token', username: 'Username', password: 'Password', apiKey: 'API key',
        apply: 'Apply', clear: 'Clear', noDocuments: 'No API documents configured.'
    };
    Object.assign(labels, theme.labels || {});
    const l = key => labels[key];
    if (theme.culture) root.lang = theme.culture;
    const methods = ['get', 'post', 'put', 'patch', 'delete', 'head', 'options', 'trace'];
    const authKey = 'monica-openapi-authorization';
    const credentials = new Map();
    const running = new Set();
    const blobs = new Map();
    let spec = {}, specUrl, loadController, currentOperations = [];

    function node(tag, className, text) {
        const element = document.createElement(tag);
        if (className) element.className = className;
        if (text != null) element.textContent = String(text);
        return element;
    }
    function button(text, action, className, title) {
        const control = node('button', className, text);
        control.type = 'button';
        if (title) control.title = title;
        if (action) control.addEventListener('click', action);
        return control;
    }
    function select(title, className) {
        const control = node('select', className);
        control.setAttribute('aria-label', title);
        return control;
    }
    function option(control, value, text) {
        const item = node('option', '', text);
        item.value = value;
        control.append(item);
    }
    function search(title) {
        const control = node('input');
        control.type = 'search';
        control.placeholder = title;
        control.setAttribute('aria-label', title);
        return control;
    }
    function safeUrl(value, base = location.href) {
        if (typeof value !== 'string' || !value.trim()) return null;
        try {
            const url = new URL(value, base);
            return ['http:', 'https:'].includes(url.protocol) && !url.username && !url.password ? url : null;
        } catch { return null; }
    }
    function link(text, destination, blank = false) {
        const url = safeUrl(destination);
        const element = node(url ? 'a' : 'span', '', text);
        if (url) {
            element.href = url.href;
            if (blank) {
                element.target = '_blank';
                element.rel = 'noopener noreferrer';
            }
        }
        return element;
    }
    function field(title, control) {
        const label = node('label', 'field');
        label.append(node('span', '', title), control);
        return label;
    }
    function description(text) { return node('p', 'description', text); }
    function badge(text, tone = '') { return node('span', 'badge ' + tone, text); }
    function pre(value) { return node('pre', '', value); }
    function table(headers) {
        const wrapper = node('div', 'table-wrap'), grid = node('table'), head = node('thead'), row = node('tr');
        headers.forEach(header => row.append(node('th', '', header)));
        head.append(row);
        const body = node('tbody');
        grid.append(head, body);
        wrapper.append(grid);
        return { wrapper, add(cells) {
            const tr = node('tr');
            for (const cell of cells) {
                const td = node('td');
                td.append(cell instanceof Node ? cell : document.createTextNode(String(cell ?? '')));
                tr.append(td);
            }
            body.append(tr);
        } };
    }
    async function copy(text, feedback) {
        try {
            await navigator.clipboard.writeText(text);
            feedback.textContent = l('copied');
        } catch { feedback.textContent = l('copyUnavailable'); }
    }
    function section(parent, title) {
        const area = node('section', 'panel');
        area.append(node('h3', '', title));
        parent.append(area);
        return area;
    }

    // Resolve local references only. Schema traversal tracks both objects and a depth bound.
    function resolveReference(reference) {
        if (typeof reference !== 'string' || !reference.startsWith('#/')) return null;
        try {
            return decodeURIComponent(reference.slice(2)).split('/').reduce((current, key) => {
                key = key.replace(/~1/g, '/').replace(/~0/g, '~');
                return current && Object.hasOwn(current, key) ? current[key] : null;
            }, spec);
        } catch { return null; }
    }
    function dereference(value, seen = new Set()) {
        while (value?.$ref && !seen.has(value)) {
            seen.add(value);
            const target = resolveReference(value.$ref);
            if (!target) break;
            value = target;
        }
        return value || {};
    }
    function schemaType(schema) {
        if (schema.$ref) return schema.$ref.split('/').pop();
        const type = Array.isArray(schema.type) ? schema.type.join(' | ') :
            (schema.type || (schema.properties ? 'object' : (schema.items ? 'array' : '')));
        return [type, schema.format].filter(Boolean).join(' · ') || '—';
    }
    function enumLabel(schema, value, index) {
        const label = schema['x-enumNames']?.[index], note = schema['x-enumDescriptions']?.[index];
        const raw = String(value);
        return (label != null && label !== raw ? label + ' (' + raw + ')' : raw) +
            (note && note !== label && note !== raw ? ' — ' + note : '');
    }
    function schemaFacts(schema) {
        const area = node('span', 'muted');
        const facts = [schemaType(schema)];
        if (schema.nullable) facts.push(l('nullable'));
        if (Object.hasOwn(schema, 'default')) facts.push(l('defaultValue') + ': ' + JSON.stringify(schema.default));
        for (const key of ['minimum', 'maximum', 'exclusiveMinimum', 'exclusiveMaximum', 'minLength', 'maxLength',
            'minItems', 'maxItems', 'minProperties', 'maxProperties', 'pattern']) {
            if (Object.hasOwn(schema, key)) facts.push(key + ': ' + schema[key]);
        }
        area.textContent = facts.join(' · ');
        if (Array.isArray(schema.enum))
            area.append(node('span', 'enum-values', l('enumValues') + ': ' +
                schema.enum.map((value, index) => enumLabel(schema, value, index)).join(', ')));
        return area;
    }
    function componentId(name) { return 'schema-' + encodeURIComponent(name); }
    function schemaTree(schema, name = '', visited = new Set(), depth = 0, required = false) {
        schema ||= {};
        const area = node('div', depth === 0 ? 'schema-tree' : 'schema-node');
        const heading = node('span', 'row');
        if (name) heading.append(node('span', 'schema-name', name));
        if (required) heading.append(badge(l('required'), 'warning'));
        if (schema.$ref) {
            const targetName = schema.$ref.split('/').pop();
            const target = resolveReference(schema.$ref);
            const jump = node('a', '', '$ref → ' + targetName);
            jump.href = '#' + componentId(targetName);
            jump.addEventListener('click', event => {
                const entry = document.getElementById(componentId(targetName));
                if (!entry) return;
                event.preventDefault();
                entry.hidden = false;
                entry.open = true;
                entry.scrollIntoView({ block: 'start' });
            });
            heading.append(jump);
            if (target && !visited.has(target) && depth < 14) {
                const expansion = node('details'), summary = node('summary');
                summary.append(heading);
                expansion.append(summary);
                expansion.addEventListener('toggle', () => {
                    if (expansion.open && expansion.children.length === 1)
                        expansion.append(schemaTree(target, '', new Set(visited).add(schema), depth + 1));
                });
                area.append(expansion);
            } else {
                area.append(heading);
                if (target) area.append(node('span', 'muted', l('recursive')));
            }
            return area;
        }
        heading.append(schemaFacts(schema));
        area.append(heading);
        if (schema.description) area.append(description(schema.description));
        if (visited.has(schema) || depth >= 14) {
            area.append(node('span', 'muted', l('recursive')));
            return area;
        }
        const next = new Set(visited).add(schema);
        for (const relation of ['allOf', 'oneOf', 'anyOf'])
            (schema[relation] || []).forEach((child, index) =>
                area.append(schemaTree(child, relation + ' [' + (index + 1) + ']', next, depth + 1)));
        for (const [key, child] of Object.entries(schema.properties || {}))
            area.append(schemaTree(child, key, next, depth + 1, schema.required?.includes(key)));
        if (schema.items) area.append(schemaTree(schema.items, 'items', next, depth + 1));
        if (schema.additionalProperties !== undefined) {
            if (typeof schema.additionalProperties === 'object')
                area.append(schemaTree(schema.additionalProperties, l('additionalProperties'), next, depth + 1));
            else area.append(node('div', 'muted', l('additionalProperties') + ': ' + schema.additionalProperties));
        }
        return area;
    }
    function nonNullAlternative(schema) {
        return [...(schema.oneOf || []), ...(schema.anyOf || [])].find(item =>
            item.type !== 'null' && !(item.nullable && Array.isArray(item.enum) && item.enum.every(v => v === null)));
    }
    function sample(schema, seen = new Set(), depth = 0, request = false) {
        schema = dereference(schema);
        if (seen.has(schema) || depth >= 10) return null;
        const next = new Set(seen).add(schema);
        if (Object.hasOwn(schema, 'example')) return schema.example;
        if (Object.hasOwn(schema, 'default')) return schema.default;
        if (schema.enum?.length) return schema.enum[0];
        const result = Object.create(null);
        const composed = [...(schema.allOf || []), ...([nonNullAlternative(schema)].filter(Boolean))];
        let scalar;
        for (const child of composed) {
            const value = sample(child, next, depth + 1, request);
            if (value && typeof value === 'object' && !Array.isArray(value)) Object.assign(result, value);
            else scalar = value;
        }
        for (const [name, property] of Object.entries(schema.properties || {})) {
            if (request && property.readOnly) continue;
            if (!request && property.writeOnly) continue;
            result[name] = sample(property, next, depth + 1, request);
        }
        if (schema.properties || Object.keys(result).length || schema.type === 'object') return result;
        if (scalar !== undefined) return scalar;
        if (schema.type === 'array' || schema.items) return [sample(schema.items, next, depth + 1, request)];
        if (schema.type === 'integer' || schema.type === 'number') return Number(schema.minimum || 0);
        if (schema.type === 'boolean') return false;
        if (schema.type === 'string') {
            if (schema.format === 'date-time') return '2000-01-01T00:00:00';
            if (schema.format === 'date') return '2000-01-01';
            if (schema.format === 'uuid') return '00000000-0000-0000-0000-000000000000';
            return '';
        }
        return null;
    }
    function sampleValue(media, request) {
        if (Object.hasOwn(media, 'example')) return media.example;
        const example = Object.values(media.examples || {})[0];
        if (example && Object.hasOwn(example, 'value')) return example.value;
        return sample(media.schema, new Set(), 0, request);
    }
    function expandedShape(schema, seen = new Set()) {
        schema = dereference(schema);
        if (seen.has(schema)) return {};
        const next = new Set(seen).add(schema), properties = Object.create(null), required = new Set();
        const shape = Object.create(null);
        for (const child of [...(schema.allOf || []), ...([nonNullAlternative(schema)].filter(Boolean))]) {
            const part = expandedShape(child, next);
            Object.assign(shape, part);
            Object.assign(properties, part.properties);
            (part.required || []).forEach(name => required.add(name));
        }
        Object.assign(shape, schema);
        Object.assign(properties, schema.properties);
        (schema.required || []).forEach(name => required.add(name));
        return { ...shape, properties, required: [...required] };
    }

    // The document's URL, not the UI URL, is the authority for relative servers.
    function requestBase(operation = {}) {
        const server = operation.servers?.[0] ?? spec.servers?.[0];
        if (server?.url) {
            const value = server.url.replace(/\{([^}]+)\}/g, (match, name) => server.variables?.[name]?.default ?? match);
            const url = safeUrl(value, specUrl);
            if (!url) throw new Error(l('invalidUrl'));
            return url;
        }
        const base = new URL(specUrl.origin);
        base.pathname = specUrl.pathname.replace(/\/swagger\/[^/]+\/swagger\.json$/i, '');
        if (base.pathname === specUrl.pathname) base.pathname = '/';
        return base;
    }
    function security(operation) {
        return operation.security === undefined ? (spec.security || []) : (operation.security || []);
    }
    function credentialKey(origin, id) { return JSON.stringify([origin, id]); }
    function supportedSchemes() {
        return Object.entries(spec.components?.securitySchemes || {}).map(([id, value]) => [id, dereference(value)])
            .filter(([, scheme]) => scheme.type === 'http' && ['bearer', 'basic'].includes(scheme.scheme?.toLowerCase()) ||
                scheme.type === 'apiKey' && ['header', 'query'].includes(scheme.in));
    }
    function readAuthorization() {
        if (!config.persistAuthorization) return;
        try {
            const pairs = JSON.parse(sessionStorage.getItem(authKey) || '[]');
            credentials.clear();
            for (const [key, value] of pairs) credentials.set(key, value);
        } catch { credentials.clear(); }
    }
    function saveAuthorization() {
        if (!config.persistAuthorization) return;
        try { sessionStorage.setItem(authKey, JSON.stringify([...credentials])); } catch { /* Storage may be unavailable. */ }
    }
    function currentOrigins() {
        const origins = new Set();
        for (const operation of [{}, ...currentOperations.map(item => item.operation)]) {
            try { origins.add(requestBase(operation).origin); } catch { /* Invalid server URLs cannot receive credentials. */ }
        }
        return [...origins];
    }
    function refreshAuthorization() {
        const authorized = currentOrigins().some(origin => supportedSchemes().some(([id]) => credentials.has(credentialKey(origin, id))));
        authorizeButton.textContent = authorized ? l('authorized') : l('authorize');
        authorizeButton.classList.toggle('authorized', authorized);
        authorizeButton.setAttribute('aria-pressed', String(authorized));
        currentOperations.forEach(item => item.previewUpdates?.forEach(update => update()));
    }
    function openAuthorization() {
        const dialog = node('dialog');
        dialog.setAttribute('aria-label', l('authorize'));
        dialog.append(node('h2', '', l('authorize')));
        const originSelect = select(l('requestOrigin'));
        currentOrigins().forEach(origin => option(originSelect, origin, origin));
        const forms = node('div');
        dialog.append(field(l('requestOrigin'), originSelect), forms);
        function renderSchemes() {
            forms.replaceChildren();
            const origin = originSelect.value;
            const schemes = supportedSchemes();
            if (!schemes.length || !origin) forms.append(description(l('noCredentials')));
            for (const [id, scheme] of schemes) {
                const area = node('section');
                area.append(node('h3', '', id + ' · ' + (scheme.scheme || scheme.type)));
                if (scheme.description) area.append(description(scheme.description));
                const browserControlled = scheme.type === 'apiKey' && scheme.in === 'header' && forbiddenHeader(scheme.name);
                if (browserControlled) area.append(description(l('headerReadOnly')));
                const key = credentialKey(origin, id);
                const existing = credentials.get(key) || {};
                const basic = scheme.scheme?.toLowerCase() === 'basic';
                const first = node('input');
                first.type = basic ? 'text' : 'password';
                first.autocomplete = 'off';
                first.value = basic ? existing.username || '' : existing.value || '';
                area.append(field(basic ? l('username') : scheme.type === 'apiKey' ? l('apiKey') : l('token'), first));
                const password = node('input');
                if (basic) {
                    password.type = 'password';
                    password.autocomplete = 'off';
                    password.value = existing.password || '';
                    area.append(field(l('password'), password));
                }
                const actions = node('div', 'row');
                const apply = button(l('apply'), () => {
                    if (first.value) credentials.set(key, basic
                        ? { username: first.value, password: password.value } : { value: first.value });
                    else credentials.delete(key);
                    saveAuthorization();
                    refreshAuthorization();
                    area.dataset.authorized = String(credentials.has(key));
                    state.textContent = credentials.has(key) ? l('authorized') : '';
                }, 'primary');
                apply.disabled = browserControlled;
                actions.append(apply, button(l('clear'), () => {
                    credentials.delete(key);
                    saveAuthorization();
                    refreshAuthorization();
                    first.value = password.value = '';
                    state.textContent = '';
                }));
                const state = badge(credentials.has(key) ? l('authorized') : '', 'success');
                actions.append(state);
                area.append(actions);
                forms.append(area);
            }
        }
        originSelect.addEventListener('change', renderSchemes);
        renderSchemes();
        dialog.append(button(l('close'), () => dialog.close()));
        dialog.addEventListener('close', () => {
            dialog.remove();
            authorizeButton.focus();
        }, { once: true });
        document.body.append(dialog);
        dialog.showModal();
    }
    const forbiddenHeaders = new Set(['accept-charset', 'accept-encoding', 'access-control-request-headers',
        'access-control-request-method', 'connection', 'content-length', 'cookie', 'cookie2', 'date', 'dnt',
        'expect', 'host', 'keep-alive', 'origin', 'referer', 'set-cookie', 'te', 'trailer', 'transfer-encoding',
        'upgrade', 'user-agent', 'via']);
    function forbiddenHeader(name) {
        name = name.toLowerCase();
        return forbiddenHeaders.has(name) || name.startsWith('proxy-') || name.startsWith('sec-');
    }
    function basicToken(username, password) {
        return btoa(Array.from(new TextEncoder().encode(username + ':' + password), byte => String.fromCharCode(byte)).join(''));
    }
    function applySecurity(operation, url, headers) {
        const schemes = new Map(supportedSchemes());
        const requirements = security(operation);
        const selected = requirements.find(requirement => Object.keys(requirement).length &&
            Object.keys(requirement).every(id => schemes.has(id) && credentials.has(credentialKey(url.origin, id))));
        if (!selected) return;
        for (const id of Object.keys(selected)) {
            const scheme = schemes.get(id), saved = credentials.get(credentialKey(url.origin, id));
            if (scheme.type === 'http') {
                if (scheme.scheme.toLowerCase() === 'bearer')
                    headers.set('Authorization', 'Bearer ' + saved.value);
                else headers.set('Authorization', 'Basic ' + basicToken(saved.username, saved.password));
            } else if (scheme.in === 'query') url.searchParams.set(scheme.name, saved.value);
            else if (!forbiddenHeader(scheme.name)) headers.set(scheme.name, saved.value);
        }
    }

    // Build the stable shell once. Document-specific content is replaced atomically on selection.
    const toolbar = node('header', 'toolbar'), toolbarInner = node('div', 'toolbar-inner');
    const documentSelect = select(l('document'));
    const operationSearch = search(l('search'));
    const authorizeButton = button(l('authorize'), openAuthorization);
    const modeButton = button(l('dark'), () => {
        const dark = root.dataset.moSwaggerMode !== 'dark';
        root.dataset.moSwaggerMode = dark ? 'dark' : 'light';
        updateMode();
        window.dispatchEvent(new CustomEvent('monica-swagger-mode', { detail: { dark, user: true } }));
    });
    function updateMode() {
        const dark = root.dataset.moSwaggerMode === 'dark';
        modeButton.textContent = dark ? l('light') : l('dark');
        modeButton.title = l(dark ? 'switchToLight' : 'switchToDark');
        modeButton.setAttribute('aria-label', modeButton.title);
        modeButton.setAttribute('aria-pressed', String(dark));
    }
    toolbarInner.append(node('span', 'brand', document.title), documentSelect, operationSearch, authorizeButton, modeButton);
    if (theme.buttons?.length) {
        const navigation = node('nav', 'mo-swagger-nav-buttons');
        navigation.setAttribute('data-mo-swagger-navigation', '');
        navigation.setAttribute('aria-label', l('navigation'));
        for (const item of [...theme.buttons].sort((a, b) => a.order - b.order)) {
            const destination = link(item.name, item.href);
            destination.className = 'mo-swagger-nav-btn';
            if (item.description) destination.title = item.description;
            navigation.append(destination);
        }
        toolbarInner.append(navigation);
    }
    toolbar.append(toolbarInner);
    const main = node('main');
    app.append(toolbar, main);
    updateMode();

    function documentKey(endpoint) {
        const url = safeUrl(endpoint.url);
        const match = url?.pathname.match(/\/swagger\/([^/]+)\/swagger\.json$/i);
        return match ? decodeURIComponent(match[1]) : endpoint.name;
    }
    const endpoints = config.urls || [];
    endpoints.forEach(endpoint => option(documentSelect, documentKey(endpoint), endpoint.name));
    const requestedDocument = new URL(location.href).searchParams.get('doc');
    if (requestedDocument) {
        const selected = endpoints.find(endpoint => documentKey(endpoint).toLowerCase() === requestedDocument.toLowerCase() ||
            endpoint.name.toLowerCase() === requestedDocument.toLowerCase());
        if (selected) documentSelect.value = documentKey(selected);
    }
    documentSelect.addEventListener('change', () => {
        const url = new URL(location.href);
        url.searchParams.set('doc', documentSelect.value);
        history.replaceState(null, '', url);
        void loadDocument();
    });
    function clearResponses() {
        for (const controller of running) controller.abort();
        for (const [url, download] of blobs) {
            URL.revokeObjectURL(url);
            download.removeAttribute('href');
            download.hidden = true;
        }
        blobs.clear();
    }
    async function loadDocument() {
        loadController?.abort();
        clearResponses();
        currentOperations = [];
        spec = {};
        specUrl = undefined;
        authorizeButton.disabled = true;
        operationSearch.value = '';
        if (!endpoints.length) {
            main.replaceChildren(description(l('noDocuments')));
            return;
        }
        main.replaceChildren(description(l('loading')));
        const endpoint = endpoints[documentSelect.selectedIndex];
        const url = safeUrl(endpoint.url);
        if (!url) {
            main.replaceChildren(node('p', 'error', l('invalidUrl')));
            return;
        }
        const controller = new AbortController();
        loadController = controller;
        try {
            const response = await fetch(url, { signal: controller.signal, credentials: 'same-origin' });
            if (!response.ok) throw new Error('HTTP ' + response.status);
            const documentModel = await response.json();
            if (controller.signal.aborted) return;
            specUrl = safeUrl(response.url) || url;
            spec = documentModel;
            renderDocument();
            authorizeButton.disabled = false;
            refreshAuthorization();
        } catch (error) {
            if (!controller.signal.aborted) main.replaceChildren(node('p', 'error', l('loadFailed') + ' ' + error.message));
        }
    }
    function renderDocument() {
        const overview = node('section', 'overview'), title = node('h1', '', spec.info?.title || document.title);
        if (spec.info?.version) title.append(badge(spec.info.version, 'info'));
        overview.append(title);
        if (spec.info?.description) overview.append(description(spec.info.description));
        const summary = node('div', 'row');
        summary.append(link(l('rawJson'), specUrl.href, true));
        try { summary.append(node('span', 'muted', l('baseUrl') + ': ' + requestBase().href)); }
        catch (error) { summary.append(node('span', 'error', error.message)); }
        overview.append(summary);
        const top = node('div', 'section-bar'), actions = node('div', 'row');
        top.append(node('h2', '', l('operations')), actions);
        const groups = new Map(), list = node('div');
        for (const [path, item] of Object.entries(spec.paths || {})) {
            for (const method of methods) {
                if (!item[method]) continue;
                const operation = item[method], tags = operation.tags?.length ? operation.tags : [l('defaultTag')];
                const record = { path, method, operation, item, elements: [] };
                currentOperations.push(record);
                for (const tag of tags) {
                    if (!groups.has(tag)) groups.set(tag, []);
                    groups.get(tag).push(record);
                }
            }
        }
        const panels = [];
        for (const [tag, records] of groups) {
            const group = node('details', 'tag-group'), heading = node('summary', '', tag);
            const count = badge(records.length, 'info');
            heading.append(count);
            const body = node('div', 'tag-body');
            const tagDescription = spec.tags?.find(item => item.name === tag)?.description;
            if (tagDescription) body.append(description(tagDescription));
            const entries = records.map(record => {
                const operation = renderOperation(record);
                body.append(operation);
                return { record, element: operation };
            });
            group.open = true;
            group.append(heading, body);
            list.append(group);
            panels.push({ group, count, entries });
        }
        const noMatches = description(l('noMatches'));
        list.append(noMatches);
        actions.append(button(l('expandAll'), () => {
            panels.forEach(({ group, entries }) => {
                if (!group.hidden) group.open = true;
                entries.forEach(({ element }) => { if (!element.hidden) element.open = true; });
            });
        }), button(l('collapseAll'), () => {
            panels.forEach(({ group, entries }) => {
                group.open = false;
                entries.forEach(({ element }) => { element.open = false; });
            });
        }));
        function filterOperations() {
            const term = operationSearch.value.trim().toLowerCase();
            let matches = 0;
            for (const { group, count, entries } of panels) {
                let visible = 0;
                for (const { record, element } of entries) {
                    const op = record.operation;
                    const text = [record.path, record.method, op.summary, op.description, op.operationId,
                        ...(op.tags?.length ? op.tags : [l('defaultTag')])].join(' ').toLowerCase();
                    element.hidden = !text.includes(term);
                    if (!element.hidden) visible++;
                }
                group.hidden = visible === 0;
                count.textContent = String(visible);
                matches += visible;
                if (term && visible) group.open = true;
            }
            noMatches.hidden = matches !== 0;
        }
        operationSearch.oninput = filterOperations;
        filterOperations();
        main.replaceChildren(overview, top, list, renderSchemas());
    }
    function renderSchemas() {
        const section = node('section', 'schema-section'), filter = search(l('searchSchemas'));
        section.append(node('h2', '', l('schemas')), filter);
        const entries = [];
        for (const [name, schema] of Object.entries(spec.components?.schemas || {})) {
            const entry = node('details', 'schema-entry');
            entry.id = componentId(name);
            entry.append(node('summary', 'schema-name', name));
            entry.addEventListener('toggle', () => {
                if (entry.open && entry.children.length === 1) entry.append(schemaTree(schema));
            });
            entries.push(entry);
            section.append(entry);
        }
        filter.addEventListener('input', () => {
            const term = filter.value.trim().toLowerCase();
            entries.forEach(entry => { entry.hidden = !entry.textContent.toLowerCase().includes(term); });
        });
        return section;
    }
    function renderOperation(record) {
        const { operation, method, path } = record;
        const details = node('details', 'operation'), heading = node('summary');
        details.dataset.path = path;
        details.dataset.method = method;
        heading.append(node('span', 'method ' + method, method.toUpperCase()), node('span', 'path', path));
        if (operation.summary) heading.append(node('span', '', operation.summary));
        if (operation.deprecated) heading.append(badge(l('deprecated'), 'warning'));
        if (security(operation).some(requirement => Object.keys(requirement).length)) heading.append(badge('🔒 ' + l('secured')));
        if (operation['x-monica-documentation-only'] === true)
            heading.append(badge(l(operation['x-monica-transport'] === 'signalr' ? 'signalrDocOnly' : 'docOnly'), 'doc-only'));
        details.append(heading);
        details.addEventListener('toggle', () => {
            if (details.open && details.children.length === 1) details.append(renderOperationDetail(record));
        });
        return details;
    }

    function parameterControl(schema, title, allowFile = false) {
        schema = expandedShape(schema);
        const multiple = schema.type === 'array' || !!schema.items;
        const item = multiple ? expandedShape(schema.items) : schema;
        let control, values;
        if (allowFile && item.format === 'binary') {
            control = node('input');
            control.type = 'file';
            control.multiple = multiple;
            values = () => [...control.files];
        } else if (item.enum?.length || item.type === 'boolean') {
            control = select(title);
            control.multiple = multiple;
            if (!multiple) option(control, '', '—');
            const choices = item.enum || [true, false];
            choices.forEach((value, index) => option(control, String(value), enumLabel(item, value, index)));
            control.selectedIndex = multiple ? -1 : 0;
            values = () => [...control.selectedOptions].map(choice => choice.value).filter(value => value !== '');
        } else if (multiple) {
            control = node('textarea');
            control.rows = 2;
            control.placeholder = l('onePerLine');
            values = () => control.value.split(/\r?\n/).filter(value => value !== '');
        } else {
            control = node('input');
            control.type = 'text';
            values = () => control.value === '' ? [] : [control.value];
        }
        control.setAttribute('aria-label', title);
        return { control, values };
    }
    function addParameterTable(parent, record, documentationOnly) {
        const parameters = [...(record.item.parameters || []), ...(record.operation.parameters || [])].map(item => dereference(item));
        const distinct = new Map(parameters.map(parameter => [parameter.in + ':' + parameter.name, parameter]));
        const inputs = [];
        if (!distinct.size) return inputs;
        const area = section(parent, l('parameters'));
        const grid = table([l('name'), l('location'), l('type'), l('description'), l('value')]);
        for (const parameter of distinct.values()) {
            const schema = parameter.schema || {}, nameCell = node('div');
            nameCell.append(node('code', '', parameter.name), document.createElement('br'),
                badge(l(parameter.required ? 'required' : 'optional'), parameter.required ? 'warning' : ''));
            const note = node('div', '', parameter.description || '');
            const readOnly = parameter.in === 'cookie' || parameter.in === 'header' && forbiddenHeader(parameter.name);
            if (readOnly) note.append(description(l(parameter.in === 'cookie' ? 'cookieReadOnly' : 'headerReadOnly')));
            const valueCell = node('div');
            if (!documentationOnly && !readOnly && ['path', 'query', 'header'].includes(parameter.in)) {
                const input = parameterControl(schema, parameter.name + ' (' + parameter.in + ')');
                input.control.hidden = true;
                valueCell.append(input.control);
                inputs.push({ ...input, parameter });
            }
            grid.add([nameCell, parameter.in, schemaFacts(expandedShape(schema)), note, valueCell]);
        }
        area.append(grid.wrapper);
        return inputs;
    }
    function showMedia(parent, content, request, onChange) {
        const types = Object.keys(content || {});
        if (!types.length) return null;
        const mediaSelect = select(l('mediaType'), 'media-select');
        types.forEach(type => option(mediaSelect, type, type));
        const json = types.find(type => type.includes('json'));
        if (json) mediaSelect.value = json;
        const body = node('div');
        parent.append(field(l('mediaType'), mediaSelect), body);
        function render() {
            const media = content[mediaSelect.value], schema = media.schema || {};
            const tree = node('details');
            tree.append(node('summary', '', l('schema')), schemaTree(schema));
            tree.open = true;
            const sampleText = JSON.stringify(sampleValue(media, request), null, 2) ?? 'null';
            const example = node('details');
            example.append(node('summary', '', l('sample')), pre(sampleText));
            body.replaceChildren(tree, example);
            onChange?.(mediaSelect.value, schema, sampleText);
        }
        mediaSelect.addEventListener('change', render);
        render();
        return mediaSelect;
    }
    function addRequestBody(parent, operation, documentationOnly, onEdit) {
        if (!operation.requestBody) return null;
        const request = dereference(operation.requestBody), area = section(parent, l('requestBody'));
        if (request.description) area.append(description(request.description));
        if (request.required) area.append(badge(l('required'), 'warning'));
        const editor = node('div');
        editor.hidden = true;
        let reader = () => ({});
        showMedia(area, request.content, true, (type, schema, sampleText) => {
            if (documentationOnly) return;
            editor.replaceChildren();
            if (type === 'multipart/form-data' || type === 'application/x-www-form-urlencoded') {
                const multipart = type === 'multipart/form-data', shape = expandedShape(schema);
                const fields = Object.entries(shape.properties).map(([name, property]) => {
                    const required = shape.required.includes(name);
                    const control = parameterControl(property, name, multipart);
                    editor.append(field(name + (required ? ' *' : ''), control.control));
                    return { name, required, ...control };
                });
                reader = () => {
                    const body = multipart ? new FormData() : new URLSearchParams();
                    const args = [];
                    for (const { name, required, values } of fields) {
                        const items = values();
                        if (required && !items.length) throw new Error(l('requiredValue') + ' ' + name);
                        items.forEach(value => {
                            body.append(name, value);
                            if (multipart) args.push(value instanceof File ? '-F' : '--form-string',
                                name + '=' + (value instanceof File ? '@' + value.name : value));
                        });
                    }
                    if (!multipart) args.push('--data', body.toString());
                    return { body, args, contentType: multipart ? null : type };
                };
            } else if (type === 'application/octet-stream') {
                const input = node('input');
                input.type = 'file';
                editor.append(field(l('requestBody'), input));
                reader = () => {
                    const file = input.files[0];
                    if (!file && request.required) throw new Error(l('requiredValue') + ' ' + l('requestBody'));
                    return file ? { body: file, contentType: type, args: ['--data-binary', '@' + file.name] } : {};
                };
            } else {
                const input = node('textarea');
                const json = type.includes('json');
                input.value = json ? sampleText : '';
                editor.append(field(l('requestBody'), input));
                if (json) {
                    const controls = node('div', 'row'), feedback = node('span', 'error');
                    controls.append(button(l('format'), () => {
                        try {
                            input.value = JSON.stringify(JSON.parse(input.value), null, 2);
                            feedback.textContent = '';
                            onEdit();
                        } catch (error) { feedback.textContent = l('invalidJson') + ' ' + error.message; }
                    }), button(l('reset'), () => {
                        input.value = sampleText;
                        feedback.textContent = '';
                        onEdit();
                    }), feedback);
                    editor.append(controls);
                }
                reader = () => {
                    if (!input.value && !request.required) return {};
                    if (!input.value) throw new Error(l('requiredValue') + ' ' + l('requestBody'));
                    if (json) {
                        try { JSON.parse(input.value); }
                        catch (error) { throw new Error(l('invalidJson') + ' ' + error.message); }
                    }
                    return { body: input.value, contentType: type, args: ['--data-binary', input.value] };
                };
            }
            onEdit();
        });
        if (!documentationOnly) {
            editor.addEventListener('input', onEdit);
            editor.addEventListener('change', onEdit);
            area.append(editor);
        }
        return { editor, read: () => reader() };
    }
    function addResponses(parent, operation) {
        const area = section(parent, l('responses'));
        for (const [status, value] of Object.entries(operation.responses || {})) {
            const response = dereference(value), row = node('details');
            const title = node('summary');
            title.append(badge(status, status.startsWith('2') ? 'success' : status.startsWith('4') || status.startsWith('5') ? 'danger' : 'info'),
                document.createTextNode(' ' + (response.description || '')));
            row.append(title);
            row.addEventListener('toggle', () => {
                if (row.open && row.children.length === 1) showMedia(row, response.content, false);
            });
            area.append(row);
        }
    }
    function makeRequest(record, inputs, requestBody) {
        const { operation, method, path } = record;
        const url = requestBase(operation), headers = new Headers();
        const pathValues = new Map(), query = [];
        for (const { parameter, values } of inputs) {
            const items = values();
            if (parameter.required && !items.length) throw new Error(l('requiredValue') + ' ' + parameter.name);
            if (!items.length) continue;
            if (parameter.in === 'path') pathValues.set(parameter.name, items.join(','));
            else if (parameter.in === 'query') items.forEach(value => query.push([parameter.name, value]));
            else if (parameter.in === 'header') headers.set(parameter.name, items.join(','));
        }
        const resolvedPath = path.replace(/\{([^}]+)\}/g, (_, name) => {
            if (!pathValues.has(name)) throw new Error(l('requiredValue') + ' ' + name);
            return encodeURIComponent(pathValues.get(name));
        });
        // Append a path to the server's mounted base; it cannot change the request origin.
        url.pathname = url.pathname.replace(/\/+$/, '') + '/' + resolvedPath.replace(/^\/+/, '');
        url.hash = '';
        query.forEach(([name, value]) => url.searchParams.append(name, value));
        const data = requestBody?.read() || {};
        if (data.contentType) headers.set('Content-Type', data.contentType);
        applySecurity(operation, url, headers);
        return { url, headers, body: data.body, method: method.toUpperCase(), args: data.args || [] };
    }
    function curl(request) {
        const quote = value => "'" + String(value).replace(/'/g, "'\\''") + "'";
        const parts = ['curl -X ' + request.method, quote(request.url.href)];
        request.headers.forEach((value, name) => parts.push('-H ' + quote(name + ': ' + value)));
        for (let index = 0; index < request.args.length; index += 2)
            parts.push(request.args[index] + ' ' + quote(request.args[index + 1]));
        return parts.join(' \\\n  ');
    }
    function renderOperationDetail(record) {
        const { operation } = record, area = node('div', 'operation-detail');
        const documentationOnly = operation['x-monica-documentation-only'] === true;
        if (operation.summary) area.append(node('h3', '', operation.summary));
        if (operation.description) area.append(description(operation.description));
        if (operation.operationId) area.append(node('div', 'muted', l('operationId') + ': ' + operation.operationId));
        if (documentationOnly) area.append(node('p', 'callout', l('docOnlyMessage') +
            (operation['x-monica-transport'] === 'signalr' ? ' ' + l('signalrMessage') : '')));

        let updatePreview = () => {};
        const inputs = addParameterTable(area, record, documentationOnly);
        const requestBody = addRequestBody(area, operation, documentationOnly, () => updatePreview());
        if (!documentationOnly) {
            const actions = node('div', 'row panel'), preview = node('div'), responseArea = node('div');
            responseArea.setAttribute('aria-live', 'polite');
            const command = pre(''), feedback = node('span', 'muted');
            const copyCommand = button(l('copyCurl'), () => copy(command.textContent, feedback), '', l('copy'));
            preview.append(node('h4', '', l('requestPreview')), command, copyCommand, feedback);
            preview.hidden = true;
            let active = false, controller, objectUrl;
            const tryButton = button(l('tryIt'), () => {
                active = !active;
                tryButton.textContent = l(active ? 'close' : 'tryIt');
                inputs.forEach(input => { input.control.hidden = !active; });
                if (requestBody) requestBody.editor.hidden = !active;
                preview.hidden = executeButton.hidden = cancelButton.hidden = !active;
                if (!active) controller?.abort();
                updatePreview();
            });
            const executeButton = button(l('execute'), execute, 'primary');
            const cancelButton = button(l('cancel'), () => controller?.abort());
            executeButton.hidden = cancelButton.hidden = true;
            cancelButton.disabled = true;
            actions.append(tryButton, executeButton, cancelButton);
            area.append(actions, preview, responseArea);

            updatePreview = () => {
                if (!active) return;
                feedback.textContent = '';
                try {
                    command.textContent = curl(makeRequest(record, inputs, requestBody));
                    command.classList.remove('error');
                    copyCommand.disabled = false;
                } catch (error) {
                    command.textContent = error.message;
                    command.classList.add('error');
                    copyCommand.disabled = true;
                }
            };
            (record.previewUpdates ||= []).push(updatePreview);
            inputs.forEach(({ control }) => {
                control.addEventListener('input', updatePreview);
                control.addEventListener('change', updatePreview);
            });

            async function execute() {
                if (controller) return;
                if (objectUrl) {
                    URL.revokeObjectURL(objectUrl);
                    blobs.delete(objectUrl);
                    objectUrl = undefined;
                }
                responseArea.replaceChildren();
                let request;
                try { request = makeRequest(record, inputs, requestBody); }
                catch (error) {
                    responseArea.append(node('p', 'error', error.message));
                    return;
                }
                controller = new AbortController();
                running.add(controller);
                executeButton.disabled = true;
                cancelButton.disabled = false;
                responseArea.append(description(l('running')));
                const start = performance.now();
                try {
                    const response = await fetch(request.url, {
                        method: request.method, headers: request.headers, body: request.body,
                        signal: controller.signal, credentials: 'same-origin', redirect: 'error'
                    });
                    const contentType = response.headers.get('content-type') || '';
                    const isText = !contentType || /^(text\/)|json|xml|javascript/i.test(contentType);
                    const payload = isText ? await response.text() : await response.blob();
                    if (controller.signal.aborted) {
                        responseArea.replaceChildren(description(l('cancelled')));
                        return;
                    }
                    const duration = Math.round(performance.now() - start);
                    const meta = node('div', 'row panel');
                    meta.append(badge(response.status + ' ' + response.statusText, response.ok ? 'success' : 'danger'),
                        node('span', 'muted', l('duration') + ': ' + duration + ' ms'));
                    responseArea.replaceChildren(meta);
                    const headerSection = section(responseArea, l('responseHeaders'));
                    const grid = table([l('name'), l('value')]);
                    response.headers.forEach((value, name) => grid.add([name, value]));
                    headerSection.append(grid.wrapper);
                    const bodySection = section(responseArea, l('responseBody'));
                    if (isText) {
                        let formatted = payload;
                        if (contentType.includes('json')) {
                            try { formatted = JSON.stringify(JSON.parse(payload), null, 2); } catch { /* Display the raw response. */ }
                        }
                        const copied = node('span', 'muted');
                        bodySection.append(pre(formatted), button(l('copyBody'), () => copy(formatted, copied), '', l('copy')), copied);
                    } else {
                        objectUrl = URL.createObjectURL(payload);
                        const download = node('a', '', l('download'));
                        download.href = objectUrl;
                        download.download = 'response.bin';
                        blobs.set(objectUrl, download);
                        bodySection.append(download);
                    }
                } catch (error) {
                    responseArea.replaceChildren(node('p', controller.signal.aborted ? 'muted' : 'error',
                        controller.signal.aborted ? l('cancelled') : l('networkError') + ' ' + error.message));
                } finally {
                    running.delete(controller);
                    controller = undefined;
                    executeButton.disabled = false;
                    cancelButton.disabled = true;
                }
            }
        }
        addResponses(area, operation);
        return area;
    }

    function onStorage(event) {
        if (config.persistAuthorization && (event.key === authKey || event.key === null)) {
            readAuthorization();
            if (specUrl) refreshAuthorization();
        }
    }
    window.addEventListener('monica-swagger-mode', updateMode);
    window.addEventListener('storage', onStorage);
    window.addEventListener('pagehide', () => {
        loadController?.abort();
        clearResponses();
        window.removeEventListener('storage', onStorage);
    });
    window.addEventListener('pageshow', event => {
        if (!event.persisted) return;
        window.addEventListener('storage', onStorage);
        readAuthorization();
        if (specUrl) refreshAuthorization();
        else void loadDocument();
    });
    readAuthorization();
    void loadDocument();
})();
