// A managed service in TypeScript, from the published contract only: an input, or a store that keeps one linear history.
import grpc from "npm:@grpc/grpc-js@1.14.0";
import loader from "npm:@grpc/proto-loader@0.8.0";

const [mode, proto, log] = Deno.args;
const contract = grpc.loadPackageDefinition(loader.loadSync(proto, { longs: Number, enums: String, defaults: false, oneofs: false })) as any;
const v1 = contract.notaro.provider.v1;
const entries = new Map<string, { revision: number; record: any }>();
const at = (key: string) => entries.get(key) ?? { revision: 0, record: undefined };
const note = (text: string) => Deno.writeTextFileSync(log, text + "\n", { append: true });
const unary = (name: string, handle: (request: any) => any) => (call: any, done: any) => {
  note(name);
  done(null, handle(call.request));
};

note(`start ${Deno.pid}`);
const server = new grpc.Server();
server.addService(v1.ProviderDiscovery.service, { Describe: unary("Describe", () => ({ role: mode === "store" ? "PROVIDER_ROLE_STORE" : "PROVIDER_ROLE_INPUT" })) });
if (mode === "store") {
  server.addService(v1.ValidationStore.service, {
    Find: unary("Find", (r) => ({ lookups: Object.fromEntries(r.fingerprints.map((f: string) => [f, { revision: `r${at(f).revision}`, record: at(f).record }])) })),
    Put: unary("Put", (r) => {
      const key = (r.record.attestation ?? r.record.composite).fingerprint, current = at(key);
      if (r.observedRevision !== `r${current.revision}`) return { result: "MUTATION_RESULT_SUPERSEDED" };
      entries.set(key, { revision: current.revision + 1, record: r.record });
      return { result: "MUTATION_RESULT_APPLIED" };
    }),
    Remove: unary("Remove", (r) => {
      entries.set(r.fingerprint, { revision: at(r.fingerprint).revision + 1, record: undefined });
      return { result: "MUTATION_RESULT_APPLIED" };
    }),
  });
} else {
  server.addService(v1.InputProvider.service, {
    GetContribution: unary("GetContribution", (r) => ({ value: new TextEncoder().encode(JSON.stringify({ identity: r.validation.identity, one: 1 })), provenance: { identity: "typescript", version: "1" } })),
  });
}

server.bindAsync(Deno.env.get("NOTARO_SERVICE_ENDPOINT")!, grpc.ServerCredentials.createInsecure(), (error: Error | null) => {
  if (error) throw error;
});

// The end of standard input is the end of the invocation.
for await (const _ of Deno.stdin.readable);
note("stop");
Deno.exit(0);
