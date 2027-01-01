namespace Xur.Domain;

public static class ModelContext
{
    public static bool Supports(Recipe recipe)=>ModelLaunchSettings.IsTextModel(recipe);
    public static void Validate(Workload workload)
    {
        if(workload.ContextTokens is not {} tokens)return;
        if(workload.Recipe.IsTranscription)
            throw new InvalidOperationException("vLLM sets the serving context automatically for this transcription model.");
        if(!Supports(workload.Recipe)||tokens is <1024 or >2097152)
            throw new InvalidOperationException("Set model serving context between 1,024 and 2,097,152 tokens.");
    }
    static string[] Flags(Recipe recipe)=>recipe.Engine switch
    {
        "llama.cpp"=>["-c","--ctx-size"],
        "QEngine"=>["--max-ctx"],
        _=>["--max-model-len"]
    };
    // Old catalog selections stored Xur's default in the command. A user's
    // explicit choice lives separately in Workload.ContextTokens.
    internal static Recipe RepairDefault(Recipe recipe)
    {
        var flags=Flags(recipe);
        var args=recipe.Command;
        var start=Array.FindIndex(args,arg=>flags.Contains(arg.Split('=')[0]));
        if(start<0)return recipe;
        var parts=args[start].Split('=',2);
        var end=start+(parts.Length==2?1:2);
        if(end>args.Length)return recipe;
        var value=parts.Length==2?parts[1]:args[start+1];
        if(!recipe.IsTranscription)
        {
            if(recipe.Engine=="llama.cpp")
            {
                if(value!="4096" && !(recipe.Id=="smollm2-135m-cpu"&&value=="2048"))return recipe;
            }
            else if(!int.TryParse(value,out var limit)||limit is <1 or >4096)return recipe;
        }
        string[] replacement=recipe.Engine=="vLLM"&&!recipe.IsTranscription?["--max-model-len","auto"]:[];
        return recipe with {Command=[..args[..start],..replacement,..args[end..]]};
    }
    public static string[] Command(Workload workload)
    {
        Validate(workload);
        if(workload.ContextTokens is not {} tokens)return workload.Recipe.Command;
        var recipe=workload.Recipe;
        var flags=Flags(recipe);
        var args=new List<string>();
        for(int i=0;i<recipe.Command.Length;i++)
        {
            var arg=recipe.Command[i];
            if(!flags.Contains(arg.Split('=')[0]))args.Add(arg);
            else if(!arg.Contains('='))i++;
        }
        args.AddRange([flags[^1],tokens.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        return args.ToArray();
    }
}
