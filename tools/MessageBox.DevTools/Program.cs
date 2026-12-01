using MessageBox.DevTools;

return args.FirstOrDefault() switch
{
    "db" => DevCommands.ResetDatabase(args.Skip(1).FirstOrDefault()),
    "send" => await DevCommands.SendSamplesAsync(),
    _ => DevCommands.PrintUsage(),
};
