using Arr;
using SwarmArr;

return args switch
{
    ["hook", var connector, var agent, var moment] => await Local.Hook(connector, agent, moment),
    ["agents", "attach", _, ..] when !args.Any(a => a is "--help" or "-h") => await Local.Attach(args),
    ["watch"] => await Watcher.Run(),
    ["mail", "wait", ..] when !args.Any(a => a is "--help" or "-h") => await Local.Wait(args),
    _ => await Cli.App.Run(args),
};

public static class Cli
{
    private static readonly Dictionary<string, string> OptionHelp = new()
    {
        ["--name"] = "BRAIN         the brain, named as in rememb-arr",
        ["--file"] = "FILE          a YAML file with any of these settings; options given as well win over it",
        ["--connector"] = "NAME     the kind of program its agents are: claude (the default)",
        ["--model"] = "MODEL        e.g. haiku, opus or whatever else its connector takes",
        ["--dir"] = "FOLDER         the folder its agent starts in, which must exist; relative to where you are",
        ["--output"] = "FOLDER      where its agents put the files they make (default: output/BRAIN in $SWARM_ARR_HOME); blank for the default",
        ["--shared"] = "BRAINS      other memories its agents use too, made if missing; or BRAIN/STRUCTURE for only part of one",
        ["--context"] = "TEXT       what its agent is told at every start, besides what its brain holds; empty clears it",
        ["--description"] = "TEXT   what the brain is for, kept in rememb-arr; create leaves a memory that exists as it is",
        ["--prompt"] = "TEXT        the agent's task",
        ["--all"] = "               the finished ones too: agents that have ended, threads with nothing unread",
        ["--agent"] = "N            only this agent",
        ["--brain"] = "BRAIN        the brain to start an agent for; elsewhere, only this brain's agents",
        ["--message"] = "TEXT       something to tell them; each reads it at its next tool call, or when it finishes",
        ["--passphrase"] = "GUID    the one it was given",
        ["--status"] = "TEXT        what it's doing now, in a few words",
        ["--version"] = "N          refuse if its configuration isn't at this version",
        ["--to"] = "BRAIN           the brain to send it to",
        ["--summary"] = "TEXT       one line, which is what an inbox shows",
        ["--detail"] = "TEXT        the rest, which only reading the thread shows",
        ["--peek"] = "              show it without marking it read",
        ["--timeout"] = "SECONDS    how long to wait (default 110)",
        ["--by"] = "NAME            who is doing this, for the history (default: $SWARM_ARR_ACTOR)",
    };

    private static readonly Command[] Commands =
    [
        new("brains list", "", "", "every configured brain", Store.On((s, _) => Brains.List(s))),
        new("brains get", "", "--name", "how one brain's agents start", Store.On((s, a) => Brains.Show(Brains.Get(s, a.One("--name")!)))) { Needs = "--name" },
        new("brains create", "", "--name --file --connector --model --dir --output --shared --context --description --by", "configure a brain, and make its memory in rememb-arr if it has none", Store.On(Brains.Create)) { Needs = "--name" },
        new("brains configure", "", "--name --file --connector --model --dir --output --shared --context --description --version --by", "change some of a brain's configuration", Store.On(Brains.Configure)) { Needs = "--name" },
        new("brains forget", "", "--name --version --by", "remove a brain's configuration; its memory isn't touched", Store.On(Brains.Forget)) { Needs = "--name" },
        new("brains history", "", "--name", "every change to a brain's configuration", Store.On((s, a) => s.History("brain", Store.Id(Brains.Get(s, a.One("--name")!))))) { Needs = "--name" },

        new("agents start", "", "--brain --prompt --model --by", "start a brain's agent in the background", Store.On(Agents.Start)) { Needs = "--brain" },
        new("agents list", "", "--brain --all", "the running agents: what each is doing, and when it last did anything", Store.On(Agents.List)),
        new("agents get", "agent", "", "everything about one agent", Store.On(Agents.GetOne)),
        new("agents attach", "", "--brain --agent", "open a running agent's own session here; leaving it (Ctrl+Z in claude) doesn't stop it", Store.On(Agents.Attach)),
        new("agents history", "agent", "", "every change to an agent's state and status", Store.On((s, a) => Agents.History(s, a.Id(0)))),
        new("agents signal", "signal", "--agent --brain --message --by", "pause, resume, stop or note, to every running agent, unless you narrow it", Store.On(Agents.Signal)),

        new("mail send", "brain", "--to --summary --detail --by", "begin a thread: mail from one brain to another", Store.On(Mail.Send)),
        new("mail reply", "brain thread", "--summary --detail --by", "answer in a thread; it goes to the other brain in it", Store.On(Mail.Reply)),
        new("mail inbox", "brain", "--all", "a brain's threads with mail it hasn't read, newest first, summaries only", Store.On(Mail.Inbox)),
        new("mail read", "brain thread", "--peek --by", "a whole thread, in detail; then it's read by that brain, unless --peek", Store.On(Mail.Read)),
        new("mail wait", "brain", "--timeout", "wait until a brain has mail it hasn't read, then show its inbox", Store.On(Mail.Inbox)),

        new("agents hello", "agent", "--passphrase", "(for agents) it has started", Store.On(Agents.Hello)),
        new("agents report", "agent", "--status", "(for agents) what it's doing", Store.On(Agents.Report)),

        new("agents check", "agent", "--moment", "", Store.On(Agents.Check)),
    ];

    public static readonly App App = new()
    {
        Name = "swarm-arr",
        About = "starts, watches and signals the swarm's agents. Each works for a brain, whose memory is in rememb-arr.",
        Commands = Commands,
        OptionHelp = OptionHelp,
        Flags = ["--all", "--peek"],
        TextOptions = ["--context", "--description", "--prompt", "--message", "--summary", "--detail"],
        PathOptions = ["--dir", "--output", BrainFile.Option],
        Expand = BrainFile.Expand,
        QueueFor = _ => Store.Name,
        Notes = """
            watch:    swarm-arr watch shows the running agents and keeps it up to date, until Ctrl+C
            signals:  pause holds an agent at its next tool call until resume; stop ends it; note only passes on --message
            mail:     each brain has an inbox of threads, each between two brains. Running agents are told of new mail
                      at their next step, or when they finish; an idle one isn't, until someone types to it
            states:   starting (hasn't said hello), working, waiting (needs you: attach), idle (finished, and ready for more),
                      pausing, paused, silent (finished without saying hello); then stopped, ended or failed
            text:     --context TEXT is the text itself; --context-file FILE takes it from a file, or - for standard input.
                      The same goes for --description, --prompt, --message, --summary and --detail
            file:     name, connector, model, dir, output, shared, and description and context, or description-file and context-file.
                      Paths in it are relative to it. brains create --file makes the brain; after changing it or a file
                      it names, brains configure --file updates it. Keys you leave out stay as they are
            output:   yaml is the default, json is for scripts, and tsv is the shortest: a header line, then a line each
            problems: {"errors": [...]} on standard error, always in JSON
            exit:     0 done, 1 refused, 2 wrong usage

            example:
              brains create --name poet --model haiku --dir . --context "You write haikus, and nothing else."
              brains create --file critic.yaml
              agents start --brain poet --prompt "Write three haikus about rain, and save them"
              agents list
              agents attach --brain poet
              agents signal pause --message "Use British spelling from now on"
              agents signal resume
              mail send critic --to poet --summary "Rain is overdone" --detail-file notes.md
              mail inbox poet
            """,
    };
}
