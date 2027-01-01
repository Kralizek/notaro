# Notaro.Build

The root hook of [Notaro](https://github.com/Kralizek/notaro) for solutions. It observes the inputs of a whole solution before
`dotnet test` builds any project, so that evidence can describe what was really tested. Add it once, next to the solution, in
`Directory.Solution.targets`:

```xml
<Project>
  <Import Project="Sdk.targets" Sdk="Notaro.Build" Version="VERSION" />
</Project>
```

Without it, a plain `dotnet test` of a solution runs normally but uses and records no evidence. Test projects also need
`Notaro.VSTest` or `Notaro.MTP`.

Notaro is an evidence engine for validations. See the [.NET guide](https://github.com/Kralizek/notaro/blob/master/docs/guide/dotnet.md), the
[other documentation](https://github.com/Kralizek/notaro/blob/master/docs/guide/README.md) and [the repository](https://github.com/Kralizek/notaro). Use the same version of all Notaro packages and of the `notaro` executable.
