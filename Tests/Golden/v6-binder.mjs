import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {readFileSync} from 'node:fs';
import {spawnSync} from 'node:child_process';

const read = file => JSON.parse(readFileSync(new URL(file, import.meta.url)));
const [command, ...args] = read('v6-frontend.config.json').v6;
const history = new Map(read('corpus.json').cases.map(v => [v.id, v]));
const migration = new Map(read('v6.0/migration.json').cases.map(v => [v.historicalId, v]));

function execute(id, input, stage, additional) {
  const request = {version: 1, language: '6.0', id, stage, ...additional,
    input: {sourceId: input.sourceId, bytesBase64: Buffer.from(input.utf8).toString('base64')}};
  const child = spawnSync(command, args, {input: JSON.stringify(request), encoding: 'utf8', timeout: 15000});
  assert.ifError(child.error);
  assert.equal(child.status, 0, child.stderr);
  return JSON.parse(child.stdout);
}

let failures = 0;
function historical(id, inspect, makeInput = () => ({})) {
  const frozen = history.get(id);
  const migrated = migration.get(id);
  assert.equal(migrated.targetStage, 'binder');
  const input = migrated.input ?? frozen.input;
  const project = {moduleId: input.sourceId, ntMode: false, imports: [], aliases: []};
  const result = execute(id, input, 'binder',
    {bindingInput: {project, frames: [], capabilities: [], ...makeInput(frozen, input, project)}});
  try {
    inspect(result, frozen, migrated);
    console.log(JSON.stringify({id, status: 'PASS', diagnostic: result.diagnostics.at(0), work: result.workUnits}));
  } catch (error) {
    failures++;
    console.log(JSON.stringify({id, status: 'FAIL', error: error.message, result}));
  }
}

function negative(result, frozen, migrated) {
  assert.equal(result.status, 'diagnostic');
  assert.equal(result.root, null);
  assert.deepEqual(result.obligations, []);
  const actual = result.diagnostics[0];
  assert.equal(actual.stage, migrated.producingStage);
  assert.equal(actual.code, frozen.expected.diagnostic.code);
  if (frozen.expected.diagnostic.span)
    assert.deepEqual(actual.primarySpan, frozen.expected.diagnostic.span);
}

historical('BIND.INNER-BORROW-BIND', negative, (test, input, project) => {
  const declared = execute(test.id, input, 'declaration', {project});
  assert.equal(declared.status, 'ok');
  const [callable] = declared.scopes.flatMap(s => s.symbols).filter(s => s.kind === 'Callable');
  assert(callable && callable.signatures.length === 1);
  return {frames: [{callableSymbolId: callable.symbolId, convention: test.setup.convention}]};
});
for (const id of [
  'BIND.ROOT-SELF', 'BIND.ORDINAL', 'BIND.DIV-ZERO', 'BIND.MIN-DIV', 'BIND.OVERFLOW',
  'BIND.DEC-OVERFLOW', 'BIND.EMPTY', 'BIND.MIX', 'BIND.BAD-SUB', 'BIND.BAD-MUL', 'BIND.BAD-DIV',
  'BIND.BAD-NEG', 'BIND.BAD-NOT', 'BIND.BAD-BRANCH', 'BIND.KOMUT-EQ',
  'BIND.OPERATOR-SECOND-SPAN', 'BIND.UNSIGNED-OVERFLOW', 'BIND.BYTE-CONDITION',
  'BIND.STRING-CONDITION', 'BIND.SIGNED-MIN-POSTFIX',
])
  historical(id, negative);

const candidateVectors = read('v6.0/candidates.json').vectors;
const kinds = {INT:'Int', DEC:'Decimal', BYTE:'Byte', CHAR:'Character', TEXT:'Text', LIST:'List', RESULT:'Result', KOMUT:'Command'};
const rights = {Access:1, Read:2, Transfer:4, Configure:8, Enter:16, Inner:32, Call:64, Bind:128, Destroy:256, Row:512};
const roleBits = names => (names ?? []).reduce((result, role) => result | rights[role], 0);
const declarationInput = sourceId => ({moduleId: sourceId, ntMode:false, imports:[], aliases:[]});
const canonical = path => path.map(s => s.normalize('NFC').toLocaleLowerCase('tr').replace(/[ \t]+/g,' '));
const routeKey = path => JSON.stringify(canonical(path));
function declaredEntries(response) {
  const entries = new Map();
  for (const scope of response.scopes)
    for (const symbol of scope.symbols)
      entries.set(JSON.stringify(symbol.path), {scopeId:scope.scopeId, symbolId:symbol.symbolId,
        entityId:symbol.entityId ?? symbol.symbolId, path:symbol.path});
  return entries;
}

// Legacy inputs declare providers by either binding dictionaries, standalone
// shape facts or explicitly visible names. Logical IDs are confined to the
// fixture provider namespace when that schema supplies no concrete identity.
function fixtureEnvironment(test, source) {
  const input = test.environment ?? test.setup?.environment ?? test.setup ?? {};
  if (Array.isArray(input.bindings)) return {...input, schema:'manifest'};
  const entries = [];
  const bindings = input.bindings ?? {};
  const grant = new Map((input.grants ?? []).map(x => [routeKey(x.path), roleBits(x.roles)]));
  if (input.removeGrant) {
    const k = routeKey(input.removeGrant.path);
    assert(grant.has(k));
    grant.set(k, grant.get(k) & ~rights[input.removeGrant.role]);
  }
  const push = (path, identity, type, extras = {}) => {
    const key = routeKey(path);
    const mask = grant.get(key);
    entries.push({ path, identity, type, ...(mask === undefined ? {} : { rolesMask:mask }), ...extras });
  };
  for (const [name, b] of Object.entries(bindings)) {
    push([name], b.identity, b.type ?? 'LIST');
    for (const [child, identity] of Object.entries(b.children ?? {})) {
      const declared = Object.values(bindings).find(candidate => candidate.identity === identity);
      const f = input.functions?.[child];
      const callable = f?.identity === identity && f.arity === 0;
      push([name,child], identity, callable ? 'KOMUT' : declared?.type ?? 'LIST', callable ?
        {signature:{convention:'ordinary',receiver:null,destination:null,explicit:[]}} : {});
      for (const [grandchild, grandId] of Object.entries(declared?.children ?? {}))
        push([name,child,grandchild], grandId, 'LIST');
    }
  }
  if (input.call) {
    const {name,receiver,args} = input.call;
    const bound = bindings[receiver[0]];
    assert(bound?.type && args.every(arg => arg === 'REF KOMUT'));
    push([name], 'fixture-call:' + name, 'KOMUT', {
      rolesMask:rights.Call,
      signature:{convention:'external',receiver:{type:bound.type,mode:'REF',requiredRoles:[receiver[1]]},
        destination:null,explicit:args.map(()=>({type:'KOMUT',mode:'REF',requiredRoles:[]}))},
    });
  }
  if (input.viableCalls) {
    // This schema gives installation facts by candidate spelling. The
    // receiver spelling and site are projected from the production AST.
    if (!source || input.allExactGrants !== true) throw new Error('Incomplete call-candidate environment');
    const syntax = execute(test.id,source,'parser',{context:null});
    const sourceBytes = Buffer.from(source.utf8);
    const suffixes = input.viableCalls.map(call => [...call.args,call.target].join(' ') + '.');
    const names = new Set(syntax.ast?.filter(n=>n.category==='TRANSFER' && n.surface?.nameSpan &&
      suffixes.every(suffix=>sourceBytes.subarray(n.span.end[0]).toString().trimStart() === suffix))
      .map(n=>sourceBytes.subarray(n.surface.nameSpan.start[0],n.surface.nameSpan.end[0]).toString()));
    if (names.size !== 1) throw new Error('Call-candidate metadata does not identify an exact receiver');
    const [receiver] = names;
    push([receiver], 'fixture-receiver:' + receiver, receiver, {rolesMask:rights.Transfer});
    for (const signature of input.viableCalls) {
      for (const argument of signature.args) {
        if (!entries.some(b=>b.path.length===1 && b.path[0]===argument))
          push([argument], 'fixture-argument:'+argument, 'INT', {rolesMask:rights.Read});
      }
      push([signature.target], 'fixture-call:'+signature.target, 'KOMUT', {
        rolesMask:rights.Call, signature:{convention:'external',
          receiver:{type:receiver,mode:'REF',requiredRoles:['Transfer']},destination:null,
          explicit:signature.args.map(()=>({type:'INT',mode:'VALUE',requiredRoles:[]}))},
      });
    }
  }
  if (input.appendArgumentType) {
    push(['ekle'], 'fixture-append', 'KOMUT', {
      signature:{convention:'external',receiver:{type:'Konsol',mode:'REF',requiredRoles:['Transfer']},
        destination:null,explicit:[{type:input.appendArgumentType,mode:'VALUE',requiredRoles:['Configure']}]},
    });
  }
  if (input.addChild) {
    const {owner,name,identity,roles} = input.addChild;
    const parent = entries.find(e => e.identity === owner);
    assert(parent);
    push([...parent.path,name], identity, 'INT', {rolesMask:roleBits(roles)});
  }
  for (const name of input.visible ?? [])
    push([name], 'fixture-visible:' + canonical([name])[0], 'LIST',
      {rolesMask:input.grantMasks?.[name] ?? 0});
  for (const [name, value] of Object.entries(input)) {
    if (!/^\p{L}/u.test(name)) continue;
    if (typeof value === 'string' && kinds[value]) push([name], 'fixture-shape:' + name, value);
    if (Array.isArray(value) && value.every(Number.isSafeInteger))
      push([name], 'fixture-shape:' + name, 'LIST',
        {payload:{kind:'LIST',items:value.map(number => ({kind:'INT',value:number}))}});
  }
  return {...input, schema:'legacy', bindings:entries,
    unlistedGrants:input.grants || input.grantMasks ? 'deny' : input.unlistedGrants};
}

function semanticInput(test, input, env) {
  const project = declarationInput(input.sourceId);
  const bindings = Array.isArray(env?.bindings) ? env.bindings : [];
  for (const binding of bindings) {
    if (!binding.path?.length || !(binding.entityId ?? binding.identity))
      throw new Error('Binding metadata lacks a path or entity identity');
    project.imports.push({
      localName: binding.path.at(-1), ownerPath: binding.path.slice(0,-1), entityId:binding.entityId ?? binding.identity,
      kind: binding.signature ? 'Callable' : 'Object',
      origin: {packageRef: 'fixture/host-surface', sourceId:null, span:null},
    });
  }
  const b1 = execute(test.id, input, 'declaration', {project});
  if (b1.status !== 'ok')
    return { project, frames: [], hosts:[], capabilities:[] };
  const entries = declaredEntries(b1);
  const hosts = [];
  const capabilities = [];
  for (const b of bindings) {
    const route = entries.get(routeKey(b.path));
    assert(route && route.entityId === (b.entityId ?? b.identity));
    const manifest = b.signature;
    const slots = slot => slot === null ? null : ({
      mode: {REF:'Ref',ROW:'Row',VALUE:'Value'}[slot.mode],
      type: kinds[slot.type] ?? 'Reference',
      nominalName: typeof slot.type === 'string' ? (kinds[slot.type] ? null : slot.type) : slot.type?.name,
      nominalModule: slot.type?.ownerModule, required: slot.requiredMask ?? roleBits(slot.requiredRoles),
    });
    const type = b.payload?.kind ?? b.payload?.type ?? b.type;
    const kind = typeof type === 'string' ? kinds[type] ?? 'Reference' : 'Reference';
    const payload = record => ({
      kind: kinds[record.kind ?? record.type] ?? 'Unknown', constant: record.value, items: record.items?.map(payload),
    });
    hosts.push({path:b.path, entityId:route.entityId,
      value: b.payload ? payload(b.payload) : {kind}, nominalModule:b.type?.ownerModule,
      nominalName: typeof b.type === 'string' ? (kinds[b.type] ? null : b.type) : b.type?.name,
      signatures: manifest ? [{id:route.entityId, convention:manifest.convention,
        receiver:slots(manifest.receiver), destination:slots(manifest.destination), explicit:manifest.explicit.map(slots), result:kinds[manifest.result ?? 'RESULT']}] : [],
      borrowed:b.lifetime?.kind === 'borrowed',
    });
    // A legacy grant or roles list is one resolved grant fact, not four
    // independent grants. Repeating its ceiling preserves exactly that fact.
    const explicit = b.rolesMask ?? (b.roles ? roleBits(b.roles) : undefined);
    const masks = [b.pathMask,b.entityMask,b.hostMask,b.inheritedCeiling];
    if (masks.some(mask => mask !== undefined) && masks.some(mask => mask === undefined))
      throw new Error('Incomplete four-way grant provenance');
    const [path, entity, host, inherited] = masks.every(mask => mask !== undefined)
      ? masks : [explicit,explicit,explicit,explicit];
    if (path === undefined) continue;
    const capability = {route,path,entity,host,inherited,
      borrowActive:b.lifetime?.activeOwnerFrame ? b.lifetime.activeOwnerFrame === env.callContext?.callerFrame : undefined};
    capabilities.push(capability);
    for (const tuple of env.tuplePolicies ?? [])
      if (tuple.entityId === route.entityId && routeKey(tuple.path) === routeKey(route.path))
        capabilities.push({...capability, tuple:tuple.coordinateTuple, tupleMask:tuple.mask});
  }
  const frames = [];
  if (test.setup?.convention) {
    const sources = b1.scopes.flatMap(scope => scope.symbols).filter(symbol =>
      symbol.kind === 'Callable' && symbol.visibility === 'lexical');
    if (sources.length !== 1)
      throw new Error('Frame convention lacks a unique source callable');
    frames.push({callableSymbolId:sources[0].symbolId, convention:test.setup.convention});
  }
  return {project, frames, hosts, capabilities, denyUnlistedCapabilities: env?.unlistedGrants === 'deny'};
}

function historicalObservation(nodes, expected) {
  const eq = (a,b) => {
    try {assert.deepEqual(a,b);return true;} catch {return false;}
  };
  const bits = value => typeof value === 'number' ? value : roleBits(String(value).split(', '));
  const path = wanted => wanted && canonical(wanted);
  const tag = kind => Object.keys(kinds).find(key => kinds[key] === kind);
  const operation = node => ({PLUS:'Add',MINUS:'Subtract',STAR:'Multiply',SLASH:'Divide'})[node.operator];
  const callNodes = nodes.filter(node=>node.call);
  const call = callNodes[0]?.call;
  const receiver = nodes[call?.receiver];
  const destination = nodes[call?.destination];
  const args = call?.explicit.map(id => nodes[id]) ?? [];
  const roots = nodes[0]?.children.map(index=>nodes[index]) ?? [];
  const declarations = nodes.filter(node=>node.kind === 'Declaration');
  const evaluate = nodes.find(node=>node.kind === 'Evaluate');
  const target = nodes[evaluate?.children[0]];
  const bind = nodes.find(node=>node.kind === 'Bind');
  const lhs = nodes[bind?.children[0]];
  const rhs = nodes[bind?.children[1]];
  const read = nodes.find(node=>node.kind === 'Read');
  const emit = nodes.find(node=>node.kind === 'Emit');
  const terminal = nodes[emit?.children[0]];
  const parameters = nodes.filter(node=>node.kind === 'Parameter').sort((a,b)=>a.ordinal-b.ordinal);
  const matcher = (node, want) => !!node && Object.entries(want).every(([key,value])=>{
    switch (key) {
      case 'path': return eq(node.route?.path,path(value));
      case 'identity': return node.route?.entityId === value;
      case 'node': return node.kind === ({Read:'Read', Access:'Reference', ChildReference:'Reference', ParameterValue:'Parameter'})[value] &&
        (value !== 'ChildReference' || node.route?.path.length > 1);
      case 'type': case 'valueType': return tag(node.value.kind) === value;
      case 'value': return eq(valueOf(node),value);
      case 'role': return (bits(node.request?.requested ?? node.requested)&rights[value]) !== 0;
      case 'roleMask': case 'requestedMask': return bits(node.request?.requested ?? node.requested) === value;
      case 'snapshot': return value === (node.kind === 'Read' || node.kind === 'Parameter' && node.operator === 'Read');
      case 'ordinal': return node.ordinal === value;
      default: return false;
    }
  });
  function valueOf(node) {
    if (node.kind === 'Group') return valueOf(nodes[node.children[0]]);
    if (node.kind === 'GroupedResult') return flattenGroup(node).map(valueOf);
    if (node.kind === 'List') return node.children.map(index=>valueOf(nodes[index]));
    return node.value.constant;
  }
  function flattenGroup(node) {
    return node.kind === 'GroupedResult' ? node.children.flatMap(i=>flattenGroup(nodes[i])) : [node];
  }
  function expression(node) {
    if (node.kind === 'Reference' || node.kind === 'Read') return node.route?.path.at(-1);
    if (node.kind === 'Binary') return [operation(node),...node.children.map(i=>expression(nodes[i]))];
    return node.value.constant;
  }
  return Object.entries(expected).every(([key,value])=>{
    switch(key) {
      case 'calls': return callNodes.length === value;
      case 'childCalls': return callNodes.filter(n=>n.route?.path.length > 1).length === value;
      case 'payloadReads': return nodes.filter(n=>n.kind === 'Read').length === value;
      case 'referenceKinds': return eq(roots.filter(n=>n.kind === 'Evaluate').map(n=>
        nodes[n.children[0]].kind === 'Reference' ? 'Access' : nodes[n.children[0]].kind),value);
      case 'node': return value === 'Eval' ? !!evaluate : value === 'Bind' ? !!bind : value === 'Read' && !!read;
      case 'value': return matcher(target,value);
      case 'identity': return (rhs ?? target)?.route?.entityId === value;
      case 'path': return eq((read ?? target)?.route?.path,path(value));
      case 'target': return call ? call.callable.path.at(-1) === value : lhs?.route?.path.at(-1) === canonical([value])[0];
      case 'argument': return matcher(args[0],value);
      case 'operand': return matcher(terminal,value) ||
        value.node === 'Access' && value.type === 'KOMUT' && terminal?.kind === 'Reference' && terminal.value.kind === 'Command';
      case 'enterSteps': return nodes.filter(n=>n.request?.requested === 'Enter').length === value;
      case 'snapshot': return value === (read?.kind === 'Read');
      case 'convention': return call?.convention.toLowerCase() === value;
      case 'receiver': return value === null ? !receiver : matcher(receiver,value) ||
        (receiver && Object.entries(value).every(([k,v])=>k === 'type' ? call.signature.receiver.nominalName === v : matcher(receiver,{[k]:v})));
      case 'receiverRole': return (bits(receiver?.request?.requested)&rights[value]) !== 0;
      case 'args': return args.length === value.length && args.every((arg,index)=>
        typeof value[index] === 'object' ? matcher(arg,value[index]) : eq(valueOf(arg),value[index]));
      case 'owner': return receiver?.route?.entityId === value;
      case 'destination': return (destination?.route?.entityId ?? null) === value;
      case 'child': case 'callable': return call?.callable.entityId === value;
      case 'explicitCount': return args.length === value;
      case 'ordinalTypes': return eq(parameters.map(p=>tag(p.value.kind) ?? p.nominalType),value);
      case 'effects': return eq(parameters.map(p=>bits(p.requested)),value);
      case 'bind': return !!rhs && Object.entries(value).every(([k,v])=>{
        if(k==='target') return lhs?.route?.path.at(-1) === canonical([v])[0];
        if(k==='newIdentity') return v === (rhs.kind === 'Parameter' && !rhs.route);
        return matcher(rhs,{[k]:v});
      });
      case 'sameIdentity': return value === (new Set(declarations.map(n=>n.route?.symbolId)).size !== declarations.length);
      case 'scopeCount': return new Set(declarations.map(n=>n.route?.scopeId)).size === value;
      case 'innerAccess': {
        const matches = declarations.filter(d=>d.route?.path.at(-1) === value.slice('inner-'.length).toLowerCase());
        return matches.length === 2 && target?.route?.scopeId === matches[1].route.scopeId &&
          target.route.symbolId === matches[1].route.symbolId;
      }
      case 'outerIdentityPreserved': return value === (declarations.length === 2 &&
        declarations[0].route?.symbolId !== declarations[1].route?.symbolId && target?.route?.symbolId === declarations[1].route?.symbolId);
      case 'selectors': return eq(roots.map(n=>nodes[n.children[0]]).map(n=>n.coordinates?.map(i=>expression(nodes[i]))),value);
      case 'declarationKeys': return eq(roots.map(n=>n.route?.path.at(-1)),value);
      case 'roles': return eq(nodes.filter(n=>n.operatorSpan && bits(n.requested) && !['Call','Access'].includes(n.request?.requested))
          .sort((a,b)=>a.operatorSpan.start.byteOffset-b.operatorSpan.start.byteOffset)
          .map(n=>Object.keys(rights).find(k=>rights[k]===bits(n.requested))),value);
      default: return false;
    }
  });
}

function projectObserved(out, expected, sourceId, fixture) {
  const nodes = out.root ?? [];
  for (const node of nodes) {
    if (node.coordinatePrefix == null || Object.getOwnPropertyDescriptor(node, 'coordinates')?.get) continue;
    const local = node.coordinates;
    Object.defineProperty(node, 'coordinates', {
      configurable:true,
      get() { return [...nodes[node.coordinatePrefix].coordinates, ...local]; },
    });
  }
  const pos = point => [point.byteOffset, point.line, point.column];
  const span = value => value ? {sourceId, start:pos(value.start), end:pos(value.end)} : null;
  const equal = (a,b) => {
    if (a === null || b === null || typeof a !== 'object' || typeof b !== 'object') return a === b;
    if (Array.isArray(a) !== Array.isArray(b)) return false;
    return Object.keys(a).length === Object.keys(b).length &&
      Object.keys(a).every(key => Object.hasOwn(b,key) && equal(a[key],b[key]));
  };
  const lower = word => word?.[0]?.toLowerCase() + word?.slice(1);
  const bits = value => typeof value === 'number' ? value : roleBits(String(value).split(', '));
  const tag = kind => Object.keys(kinds).find(key => kinds[key] === kind);
  const roleMask = {...rights,Explicit:rights.Call};
  const expectedRoleSpan = expected.operatorSpan ?? expected.roleSpan;
  const eligible = nodes.filter(n =>
    (!expectedRoleSpan || equal(span(n.operatorSpan ?? n.request?.span), expectedRoleSpan)) &&
    (!expected.path || equal(n.route?.path, canonical(expected.path))) &&
    (!expected.selectedPath || equal(n.route?.path, canonical(expected.selectedPath))) &&
    (!expected.role || (bits(n.requested) | bits(n.request?.requested)) & roleMask[expected.role]));
  const candidate = eligible.find(n => n.coordinates?.length) ?? eligible.find(n => n.operandSpan) ?? eligible[0];
  const actualCall = nodes.find(n => n.call)?.call;
  const receiver = nodes[actualCall?.receiver];
  const destination = nodes[actualCall?.destination];
  const callable = nodes.find(n => n.request?.requested === 'Call');
  const operands = actualCall?.explicit.map(index => nodes[index]) ?? [];
  const diagnostic = out.diagnostics?.[0];
  const tested = {};
  const put = (key, observation) => {if (key in expected && observation !== undefined) tested[key] = observation;};
  const nodeName = node => node?.route?.path?.at(-1);
  const valueObject = value => ({kind:tag(value.kind),value:value.constant});
  const equalsName = (node, name) => typeof name === 'string' && nodeName(node) === canonical([name])[0];
  const compareSlot = (actual,wanted) => actual == null || wanted == null ? actual == null && wanted == null :
    actual.mode.toUpperCase() === wanted.mode && bits(actual.required) === wanted.requiredMask &&
    (typeof wanted.type === 'object'
      ? actual.nominalName === wanted.type.name && actual.nominalModule === wanted.type.ownerModule
      : tag(actual.type) === wanted.type);
  if (actualCall) {
    put('callableIdentity', actualCall.callable.entityId === expected.callableIdentity);
    put('callable', actualCall.callable.path.at(-1) === canonical([expected.callable ?? ''])[0]);
    put('convention',lower(actualCall.convention) === expected.convention);
    put('receiver',equalsName(receiver,expected.receiver));
    put('destination',expected.destination === null ? destination === undefined : equalsName(destination,expected.destination));
    put('owner',equalsName(receiver,expected.owner) || equalsName(candidate,expected.owner));
    const wanted = expected.physicalSignature;
    if (wanted) {
      const actual = actualCall.signature;
      put('physicalSignature',lower(actual.convention) === wanted.convention && tag(actual.result) === wanted.result &&
        compareSlot(actual.receiver,wanted.receiver) && compareSlot(actual.destination,wanted.destination) &&
        actual.explicit.length === wanted.explicit.length && actual.explicit.every((slot,index)=>compareSlot(slot,wanted.explicit[index])));
    }
    if (expected.operands) put('operands',operands.length === expected.operands.length && operands.every((operand,index)=>{
      const want = expected.operands[index];
      const signature = actualCall.signature.explicit[index];
      return signature.mode.toUpperCase() === want.mode && tag(operand.value.kind) === want.type &&
        (!Object.hasOwn(want,'value') || equal(operand.value.constant,want.value)) &&
        (!Object.hasOwn(want,'requestedMask') || bits(operand.request?.requested ?? operand.requested) === want.requestedMask);
    }));
    if (expected.args) put('args',operands.length === expected.args.length && operands.every((arg,index)=>{
      const want = expected.args[index];
      if (typeof want === 'number' || typeof want === 'string') return equal(arg.value.constant,want);
      if (want.node === 'Add') {
        let expression = arg;
        while (expression.kind === 'Group' && expression.children.length === 1)
          expression = nodes[expression.children[0]];
        return expression.kind === 'Binary' && expression.operator === 'PLUS' &&
          expression.children.length === 2 && expression.children.map(i=>nodes[i]).every(operand=>
            operand.span.start.byteOffset >= expression.span.start.byteOffset &&
            operand.span.end.byteOffset <= expression.span.end.byteOffset);
      }
      return (!want.type || tag(arg.value.kind) === want.type) &&
        (!want.path || equal(arg.route?.path,canonical(want.path))) &&
        (!want.role || (bits(arg.request?.requested ?? arg.requested) & roleMask[want.role]) !== 0) &&
        (!Object.hasOwn(want,'value') || equal(arg.value.constant,want.value));
    }));
  }
  if (candidate) {
    put('path',expected.path ? equal(candidate.route?.path,canonical(expected.path)) : undefined);
    put('role',true);
    for (const key of ['operandSpan','selectorSpan','terminalNameSpan'])
      put(key,candidate[key] ? equal(span(candidate[key]),expected[key]) : undefined);
    for (const key of ['operatorSpan','roleSpan'])
      put(key,equal(span(candidate.operatorSpan ?? candidate.request?.span),expected[key]));
    put('placement',candidate.wholePathRole ? expected.placement === 'wholePathPrefix' :
      candidate.placement ? lower(candidate.placement) === expected.placement : undefined);
    put('ordinal',candidate.ordinal === expected.ordinal);
    put('requestedMask',bits(candidate.request?.requested ?? candidate.requested) === expected.requestedMask);
    put('selectedPath',expected.selectedPath ? equal(candidate.route?.path,canonical(expected.selectedPath)) : undefined);
    if (candidate.coordinates?.length) {
      const coords = candidate.coordinates.map(i => nodes[i]);
      const tuple = coords.map(n=>n.value.constant);
      const spans = coords.map(n=>span(n.span));
      put('coordinates',equal(spans,expected.coordinates));
      put('coordinateSpans',equal(spans,expected.coordinateSpans));
      put('tuple',equal(tuple,expected.tuple));
      put('coordinateTuple',equal(tuple,expected.coordinateTuple));
      put('rowLocator',Boolean(candidate.request?.tuple) === expected.rowLocator);
      const want = expected.selected;
      if (want) put('selected',equal(candidate.route?.path,canonical(want.path)) &&
        candidate.route?.entityId === want.entityId && equal(tuple,want.coordinateTuple) &&
        equal(valueObject(candidate.value),want.value) &&
        Boolean(candidate.request?.tuple) === (want.argumentMode === 'ROW'));
    }
    put('value',equal(valueObject(candidate.value),expected.value));
  }
  const sourceRead = nodes.find(n => n.kind === 'Read');
  if (sourceRead) {
    put('payload', equal(valueObject(sourceRead.value),expected.payload));
    put('selectedChild',expected.selectedChild ? equal(sourceRead.route?.path,canonical(expected.selectedChild)) : undefined);
  }
  if (expected.scopeSpans) {
    const scopes = nodes.filter(n => n.request?.requested === 'Enter').sort((a,b)=>a.span.start.byteOffset-b.span.start.byteOffset);
    put('scopeSpans',scopes.length === expected.scopeSpans.length && scopes.every((step,index)=>{
      const wanted = expected.scopeSpans[index];
      return equal(step.route.path,canonical(wanted.path)) && equal(span(step.span),wanted.span) &&
        equal(span(step.operandSpan),wanted.base) && equal(span(step.operatorSpan),wanted.role);
    }));
  }
  if (callable) put('callableSpan',equal(span(callable.operandSpan),expected.callableSpan));
  const policies = Object.values(expected.permissions ?? {}).flat();
  const checked = diagnostic?.permission?.checked ?? out.obligations;
  if (policies.length && policies.every(item => Array.isArray(item?.path) && item.entityId) && checked?.length) {
    put('permissions',policies.every(item => checked.some(obligation =>
      equal(obligation.request.route.path, canonical(item.path)) &&
      obligation.request.route.entityId === item.entityId &&
      bits(obligation.request.requested) === item.requestedMask &&
      obligation.effective !== null && bits(obligation.effective) === item.effectiveMask)));
  }
  if (!candidate && diagnostic?.permission) {
    const hit = diagnostic.permission.checked.find(obligation => expected.path &&
      equal(obligation.request.route.path,canonical(expected.path)) &&
      (!expected.role || bits(obligation.request.requested) === roleMask[expected.role]));
    if (hit) {
      put('path',true);
      put('role',true);
      put('roleSpan',equal(span(hit.request.span),expected.roleSpan));
    }
  }
  if (diagnostic?.permission) {
    put('missingMask',bits(diagnostic.permission.missing) === expected.missingMask);
    put('dispatch',expected.dispatch === false && out.root === null);
  }
  if (expected.candidates && diagnostic?.alternatives) {
    put('candidates',diagnostic.alternatives.length === expected.candidates.length && expected.candidates.every(want =>
      diagnostic.alternatives.some(got => equal(got.route.path,canonical(want.path)) &&
        lower(got.placement) === want.placement && bits(got.requested) === roleMask[want.role])));
  }
  if (expected.accepted === true && fixture?.environment?.identities) {
    const labels = fixture.environment.identities;
    const entry = nodes.find(n=>n.kind === 'Evaluate');
    const reference = nodes[entry?.children[0]];
    if (reference?.route) {
      const spelling = Object.keys(labels).find(name=>equalsName(reference,name));
      put('accepted',out.status === 'ok' && spelling !== undefined);
      put('node',reference.kind === 'Reference' && expected.node === 'Access');
      const declaration = nodes.find(n=>n.kind === 'Declaration' && n.route &&
        n.route.scopeId === reference.route.scopeId && equal(n.route.path,reference.route.path));
      put('identity',spelling !== undefined && declaration?.route.symbolId === reference.route.symbolId &&
        declaration.route.entityId === reference.route.entityId && labels[spelling] === expected.identity);
    }
  }
  if (expected.observation && out.root) put('observation',historicalObservation(nodes,expected.observation));
  return { tested, pending: Object.keys(expected).filter(k => !(k in tested)) };
}

function resolutionControls() {
  const overlay = read('v6.0/binder-resolution.json');
  assert.equal(overlay.version, 1);
  assert.equal(overlay.authority, 'https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7456449901');
  assert.equal(createHash('sha256').update(readFileSync(new URL('corpus.json', import.meta.url))).digest('hex'), overlay.corpusSha256);
  assert.equal(createHash('sha256').update(readFileSync(new URL('v6.0/migration.json', import.meta.url))).digest('hex'), overlay.migrationSha256);
  assert.deepEqual(overlay.cases.map(c => c.id), ['BIND.SELF-CHILD', 'BIND.SELF-ESCAPE', 'BIND.GROUP-AMBIG']);
  return new Map(overlay.cases.map(resolution => {
    const test = history.get(resolution.id);
    const migrated = migration.get(resolution.id);
    assert.deepEqual(resolution.original, {input:test.input,setup:test.setup,expected:test.expected});
    assert.deepEqual(resolution.migrationInput, migrated.input ?? test.input);
    return [resolution.id,resolution];
  }));
}

function checkResolution(test, spec, input, result) {
  const diagnostic = result.diagnostics?.[0];
  assert.equal(result.root, null);
  assert.deepEqual(result.obligations, []);
  assert.equal(diagnostic?.stage, spec.corrected.stage);
  assert.equal(diagnostic?.code, spec.corrected.code);
  if (spec.corrected.bytes) {
    assert.equal(diagnostic.primarySpan.sourceId, input.sourceId);
    assert.deepEqual([diagnostic.primarySpan.start[0],diagnostic.primarySpan.end[0]], spec.corrected.bytes);
  } else {
    assert.equal(diagnostic.primarySpan, null);
    assert.equal(diagnostic.locator.kind, 'package');
  }
  const successor = spec.successor === 'MANIFEST-AMBIG'
    ? manifestSuccessor(test,input) : receiverSuccessor(spec);
  return {group:'migration',id:test.id,status:'ROOT_RESOLVED',
    original:spec.original.expected, corrected:diagnostic, successor};
}

function manifestSuccessor(test, input) {
  const [one, two] = test.setup.environment.bindings;
  const single = {bindings:[one]};
  const model = semanticInput(test, input, single);
  const other = semanticInput(test, input, {bindings:[two]}).hosts[0].signatures[0];
  const first = model.hosts[0];
  const invoke = (signatures, capabilities = model.capabilities) => execute(test.id,input,'binder',{
    bindingInput:{...model,hosts:[{...first,signatures}],capabilities},
  });
  const take = result => result.diagnostics?.[0];
  const original = invoke([first.signatures[0],other]);
  assert.equal(take(original)?.code, 'E_AMBIG');
  assert.equal(take(original)?.stage, 'binder');
  assert.equal(original.root, null);
  assert.deepEqual(original.obligations, []);
  const byte = Buffer.from(input.utf8).indexOf('ile');
  assert.deepEqual([take(original).primarySpan.start[0],take(original).primarySpan.end[0]], [byte, byte+3]);
  const alternate = invoke([other,first.signatures[0]],[]);
  assert.deepEqual(take(alternate),take(original));
  for (const signature of [first.signatures[0],other])
    assert.equal(invoke([signature]).status,'ok');
  for (const signatures of [[first.signatures[0],first.signatures[0]],[first.signatures[0],{...first.signatures[0],id:'distinct-id'}]])
    assert.equal(invoke(signatures).status,'invalid-input');
  return {status:'PASS',diagnostic:take(original)};
}

function receiverSuccessor(spec) {
  const setup = fixtureEnvironment({setup:spec.original.setup});
  const child = setup.bindings.find(b => b.path.join('/') === 'Ekran/Yenile');
  assert.equal(child.identity,'refresh');
  const parent = setup.bindings.find(b => b.identity === spec.original.setup.self);
  assert.equal(parent.identity,'screen');
  parent.type = 'Ekran';
  const panel = setup.bindings.find(b => b.path.length === 1 && b.path[0] === 'Panel');
  assert(panel);
  setup.bindings.push({path:[parent.path[0],panel.path[0]],identity:panel.identity,type:'INT',
    payload:{kind:'INT',value:7},rolesMask:rights.Access|rights.Read});
  const alias = 'YedekYenile';
  setup.bindings.push({path:[alias],identity:child.identity,type:'KOMUT',rolesMask:rights.Access});
  const sourceId = 'receiver-successor.ns';
  const prefix = 'oluştur |Sına|: Ekran { ';
  const invoke = (fragment, access = true, enter = true) => {
    const source = {sourceId, utf8:prefix + fragment + ' }'};
    const model = semanticInput({id:spec.id}, source, setup);
    const declared = execute(spec.id,source,'declaration',{project:model.project});
    assert.equal(declared.status,'ok');
    const callable = declared.scopes[0].symbols.find(s => s.rawName === 'Sına');
    assert.equal(callable.signatures[0].parameters[0].typeText,'Ekran');
    const owner = declared.scopes[0].symbols.find(s => s.entityId === parent.identity);
    model.frames = [{callableSymbolId:callable.symbolId,convention:'external',
      receiverSymbolId:owner.symbolId,borrowFrameId:'receiver-witness-frame'}];
    model.capabilities = model.capabilities.map(policy => {
      if (policy.route.entityId === parent.identity && !enter) return {...policy,path:0};
      if (policy.route.entityId === child.identity && policy.route.path.length === 2 && !access)
        return {...policy,path:0};
      return policy;
    });
    return execute(spec.id,source,'binder',{bindingInput:model});
  };
  const fragment = spec.migrationInput.utf8;
  const actual = invoke(fragment);
  const target = {path:['ekran','yenile'],entityId:'refresh'};
  const success = invoke('bu daki Yenile.');
  assert.equal(success.status,'ok');
  const graph = success.root;
  const [declaration] = graph[0].children.map(i=>graph[i]);
  const [body] = declaration.children.map(i=>graph[i]);
  const [program] = body.children.map(i=>graph[i]);
  const [evaluate] = program.children.map(i=>graph[i]);
  assert.deepEqual([declaration.kind,body.kind,program.kind,evaluate.kind],['Declaration','Body','Program','Evaluate']);
  const [reference] = evaluate.children.map(i=>graph[i]);
  assert(reference?.borrowed && reference.kind === 'Reference');
  const [enter] = reference.children.map(i=>graph[i]);
  assert.equal(enter.request.requested,'Enter');
  assert.equal(enter.route.entityId,parent.identity);
  assert.equal(reference.borrowFrameId,'receiver-witness-frame');
  assert.deepEqual(reference.route.path,target.path);
  assert(!success.root.some(n => n.kind === 'Call' || n.kind === 'Read'));
  assert.deepEqual(success.obligations.map(o => o.request.requested).sort(),['Access','Enter']);
  for (const [access,enter] of [[false,true],[true,false]]) {
    const failed = invoke('bu daki Yenile.',access,enter);
    assert.equal(failed.diagnostics[0].code,'E_PERMISSION');
    assert.match(failed.diagnostics[0].message,/rights/);
    assert.equal(failed.root,null);
  }
  const snapshot = invoke('X: bu daki Panel in.');
  assert.equal(snapshot.status,'ok');
  const read = snapshot.root.find(n=>n.kind === 'Read');
  assert.equal(read.value.constant,7);
  assert.equal(read.borrowed,false);
  assert.deepEqual(read.route.path,['ekran','panel']);
  assert.deepEqual(snapshot.obligations.map(o=>o.request.requested).sort(),['Enter','Read']);
  if (spec.successor === 'SELF-ESCAPE') {
    assert.equal(actual.diagnostics[0].stage,'permission');
    assert.equal(actual.diagnostics[0].code,'E_PERMISSION');
    assert.match(actual.diagnostics[0].message,/Borrowed reference cannot escape/);
    assert.equal(actual.root,null);
    assert.deepEqual(actual.obligations,[]);
  } else assert.equal(actual.status,'ok');
  return {status:'PASS',wrapperBytes:Buffer.byteLength(prefix),diagnostic:actual.diagnostics[0]};
}

function ledgerRun(onlyResolved = false, onlyVectors = false) {
  const resolutions = resolutionControls();
  function observe(test, input, expectedProducer, group) {
    let out;
    try {
      const bindingInput = semanticInput(test, input, fixtureEnvironment(test,input));
      const projection = execute(test.id, input, 'binder', {bindingInput, staticOnly:true});
      out = execute(test.id, input, 'binder', {bindingInput});
      console.log(JSON.stringify({group:'static-' + group, id:test.id, status:projection.status,
        actual:projection.diagnostics?.[0] ?? projection.error,
        ...projectObserved(projection, test.expected, input.sourceId,test), work:projection.workUnits}));
    } catch (error) {
      failures++;
      console.log(JSON.stringify({group:'static-' + group, id:test.id,status:'BLOCKED',reason:error.message}));
      console.log(JSON.stringify({group, id:test.id,status:'BLOCKED',reason:error.message}));
      return;
    }
    const expected = test.expected;
    const resolution = resolutions.get(test.id);
    if (resolution) {
      try { console.log(JSON.stringify(checkResolution(test,resolution,input,out))); }
      catch (error) {
        failures++;
        console.log(JSON.stringify({group,id:test.id,status:'BLOCKED',actual:out.diagnostics?.[0],reason:error.message}));
      }
      return;
    }
    const actual = out.diagnostics?.[0];
    if (expected.diagnostic && actual) {
      const span = expected.diagnostic.span;
      const matching = actual.code === expected.diagnostic.code && actual.stage === expectedProducer &&
        (!span || JSON.stringify(actual.primarySpan) === JSON.stringify(span));
      const fields = projectObserved(out,expected,input.sourceId,test);
      const complete = matching && fields.pending.every(key => key === 'diagnostic') &&
        Object.values(fields.tested).every(Boolean) && !expected.diagnostic.selection;
      if (!complete) failures++;
      console.log(JSON.stringify({group,id:test.id,status:complete?'PASS':matching?'DIAGNOSTIC_MATCH':'BLOCKED',
        actual, expected:expected.diagnostic,producer:expectedProducer,...fields,work:out.workUnits}));
    } else {
      const fields = projectObserved(out, expected, input.sourceId,test);
      const passed = out.status === 'ok' && fields.pending.length === 0 && Object.values(fields.tested).every(Boolean);
      if (!passed) failures++;
      console.log(JSON.stringify({group,id:test.id,status:passed?'PASS':'BLOCKED',actual:actual ?? out.error ?? out.status,
        ...fields, work:out.workUnits}));
    }
  }
  assert.equal(candidateVectors.filter(test => test.stage === 'binder').length, 50);
  assert.equal(candidateVectors.filter(test => test.stage === 'permission').length, 3);
  assert.equal([...migration.values()].filter(test => test.targetStage === 'binder').length, 72);
  for (const test of candidateVectors.filter(test => !onlyResolved && ['binder','permission'].includes(test.stage)))
    observe(test, test.input, test.producingStage ?? test.stage, test.stage);
  for (const entry of migration.values()) {
    if (onlyVectors || entry.targetStage !== 'binder' || onlyResolved && !resolutions.has(entry.historicalId)) continue;
    const test = history.get(entry.historicalId);
    observe(test, entry.input ?? test.input, entry.producingStage, 'migration');
  }
}

if (process.argv.includes('--trace')) {
  const id = process.argv[process.argv.indexOf('--trace')+1];
  const test = history.get(id) ?? candidateVectors.find(x=>x.id===id);
  const input = migration.get(id)?.input ?? test.input;
  const bindingInput = semanticInput(test,input,fixtureEnvironment(test,input));
  console.log(JSON.stringify(execute(id,input,'binder',{bindingInput})));
}
if (process.argv.includes('--ledger')) ledgerRun();
if (process.argv.includes('--resolution')) ledgerRun(true);
if (process.argv.includes('--vectors')) ledgerRun(false,true);

process.exitCode = failures ? 1 : 0;
