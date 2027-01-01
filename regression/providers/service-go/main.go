// A managed service in Go, from the published contract only: an input, or a store that keeps one linear history.
// It does what ../service.ts does, for systems on which Deno cannot listen on a Unix domain socket.
package main

import (
	"context"
	"fmt"
	"io"
	"net"
	"os"
	"path/filepath"
	"strings"
	"sync"

	"github.com/bufbuild/protocompile"
	"google.golang.org/grpc"
	"google.golang.org/protobuf/reflect/protoreflect"
	"google.golang.org/protobuf/types/dynamicpb"
)

type entry struct {
	revision int
	record   protoreflect.Message
}

var (
	lock    sync.Mutex
	entries = map[string]entry{}
	log     string
)

func main() {
	mode, proto := os.Args[1], os.Args[2]
	log = os.Args[3]
	compiler := protocompile.Compiler{Resolver: protocompile.WithStandardImports(&protocompile.SourceResolver{ImportPaths: []string{filepath.Dir(proto)}})}
	files, err := compiler.Compile(context.Background(), filepath.Base(proto))
	check(err)
	services := files[0].Services()
	note(fmt.Sprintf("start %d", os.Getpid()))

	server := grpc.NewServer()
	role := map[string]string{"input": "PROVIDER_ROLE_INPUT", "store": "PROVIDER_ROLE_STORE"}[mode]
	register(server, services.ByName("ProviderDiscovery"), map[string]handler{"Describe": func(_, r protoreflect.Message) { setEnum(r, "role", role) }})
	if mode == "store" {
		register(server, services.ByName("ValidationStore"), map[string]handler{"Find": find, "Put": put, "Remove": remove})
	} else {
		register(server, services.ByName("InputProvider"), map[string]handler{"GetContribution": contribute})
	}

	listener, err := net.Listen("unix", strings.TrimPrefix(os.Getenv("NOTARO_SERVICE_ENDPOINT"), "unix:"))
	check(err)
	go func() { check(server.Serve(listener)) }()

	// The end of standard input is the end of the invocation.
	_, _ = io.Copy(io.Discard, os.Stdin)
	note("stop")
}

type handler func(request, response protoreflect.Message)

// register implements the methods that have a handler. gRPC answers UNIMPLEMENTED for the others.
func register(server *grpc.Server, service protoreflect.ServiceDescriptor, handlers map[string]handler) {
	description := grpc.ServiceDesc{ServiceName: string(service.FullName()), HandlerType: (*any)(nil)}
	for name, handle := range handlers {
		method := service.Methods().ByName(protoreflect.Name(name))
		description.Methods = append(description.Methods, grpc.MethodDesc{MethodName: name, Handler: func(_ any, _ context.Context, decode func(any) error, _ grpc.UnaryServerInterceptor) (any, error) {
			request, response := dynamicpb.NewMessage(method.Input()), dynamicpb.NewMessage(method.Output())
			if err := decode(request); err != nil {
				return nil, err
			}
			lock.Lock()
			defer lock.Unlock()
			note(name)
			handle(request, response)
			return response, nil
		}})
	}
	server.RegisterService(&description, struct{}{})
}

func contribute(request, response protoreflect.Message) {
	identity := get(get(request, "validation").Message(), "identity").String()
	set(response, "value", protoreflect.ValueOfBytes(fmt.Appendf(nil, `{"identity":%q,"one":1}`, identity)))
	provenance := response.Mutable(field(response, "provenance")).Message()
	set(provenance, "identity", protoreflect.ValueOfString("go"))
	set(provenance, "version", protoreflect.ValueOfString("1"))
}

func find(request, response protoreflect.Message) {
	lookups, wanted := response.Mutable(field(response, "lookups")).Map(), get(request, "fingerprints").List()
	for i := range wanted.Len() {
		key := wanted.Get(i).String()
		lookup := lookups.NewValue()
		set(lookup.Message(), "revision", protoreflect.ValueOfString(revision(key)))
		if record := entries[key].record; record != nil {
			set(lookup.Message(), "record", protoreflect.ValueOfMessage(record))
		}
		lookups.Set(protoreflect.ValueOfString(key).MapKey(), lookup)
	}
}

func put(request, response protoreflect.Message) {
	record := get(request, "record").Message()
	kind := record.WhichOneof(record.Descriptor().Oneofs().Get(0))
	key := get(record.Get(kind).Message(), "fingerprint").String()
	if get(request, "observed_revision").String() != revision(key) {
		setEnum(response, "result", "MUTATION_RESULT_SUPERSEDED")
		return
	}
	entries[key] = entry{entries[key].revision + 1, record}
	setEnum(response, "result", "MUTATION_RESULT_APPLIED")
}

func remove(request, response protoreflect.Message) {
	key := get(request, "fingerprint").String()
	entries[key] = entry{entries[key].revision + 1, nil}
	setEnum(response, "result", "MUTATION_RESULT_APPLIED")
}

func revision(key string) string { return fmt.Sprintf("r%d", entries[key].revision) }

func field(m protoreflect.Message, name string) protoreflect.FieldDescriptor {
	if f := m.Descriptor().Fields().ByName(protoreflect.Name(name)); f != nil {
		return f
	}
	panic(fmt.Sprintf("%s has no field %s", m.Descriptor().FullName(), name))
}

func get(m protoreflect.Message, name string) protoreflect.Value { return m.Get(field(m, name)) }

func set(m protoreflect.Message, name string, value protoreflect.Value) { m.Set(field(m, name), value) }

func setEnum(m protoreflect.Message, name, value string) {
	f := field(m, name)
	m.Set(f, protoreflect.ValueOfEnum(f.Enum().Values().ByName(protoreflect.Name(value)).Number()))
}

func note(text string) {
	file, err := os.OpenFile(log, os.O_APPEND|os.O_CREATE|os.O_WRONLY, 0o600)
	check(err)
	defer file.Close()
	_, err = fmt.Fprintln(file, text)
	check(err)
}

func check(err error) {
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}
