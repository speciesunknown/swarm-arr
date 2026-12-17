using Arr;
using SwarmArr;

// The command line. arr-server does the work; this shows the help, reads files and asks it, and does what must happen
// here: an agent's hook, opening its session, watching, and waiting for mail.
args = Places.Take(args);
return args switch
{
    ["hook", var connector, var agent, var moment] => await Local.Hook(connector, agent, moment),
    ["agents", "attach", _, ..] when !args.Any(a => a is "--help" or "-h") => await Local.Attach(args),
    ["watch"] => await Watcher.Run(),
    ["mail", "wait", ..] when !args.Any(a => a is "--help" or "-h") => await Local.Wait(args),
    _ => await Cli.App.Run(args),
};
