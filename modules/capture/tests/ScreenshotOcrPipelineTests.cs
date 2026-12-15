using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QingJie;

// Synthetic geometry only. These checks never need a provider, an OCR process,
// a screenshot file, a user profile or an interactive desktop.
internal static class ScreenshotOcrPipelineTests {
    static BitmapSource Band(bool extraColumn){
        const int width=440,height=60;
        var data=new byte[width*height];
        for(int y=0;y<height;y++)for(int x=0;x<width;x++){
            bool ink=y>=22&&y<38&&(x<3||x>=width-3||
                ((x>=64&&x<228||extraColumn&&x>=310&&x<407)&&x%6<3));
            data[y*width+x]=(byte)(ink?24:244);
        }
        var image=BitmapSource.Create(width,height,96,96,PixelFormats.Gray8,null,data,width);
        image.Freeze();return image;
    }
    static WordBox Word(string text,int line,Rect rect){
        return new WordBox{Text=text,Line=line,Box=rect,Confidence=.97,ConfidenceSource=OcrConfidenceSource.Model};
    }
    static OcrPage Story(double scale,bool structured){
        var page=new OcrPage();
        var paragraph=new TranslationRegion{Box=Rect.Empty,Lines=0};
        Action<string,double,double,double> add=(text,y,w,h)=>{
            var rect=new Rect(20*scale,y*scale,w*scale,h*scale);
            page.Words.Add(Word(text,page.Words.Count,rect));
            paragraph.SourceLines.Add(new TranslationSourceLine{Text=text,Box=rect});
            paragraph.Box.Union(rect);paragraph.Lines++;
        };
        add("A short section",8,125,14);
        add("A very long headline",31,226,25);
        add("continues across",58,212,19);
        add("three lines",82,135,20);
        add("An independent note",113,156,15);
        OcrService.IndexText(page);
        paragraph.Text=string.Join("\n",paragraph.SourceLines.Select(l=>l.Text));
        if(structured)page.TranslationRegions.Add(paragraph);
        return page;
    }
    static void CheckHeadline(Action<bool,string> check){
        var rows=new[]{
            new TranslationRegion{Text="CULTURE",Box=new Rect(15,12,100,12)},
            new TranslationRegion{Text="This year's outdoor festival\nopens in early summer",Box=new Rect(15,32,280,52),Lines=2},
            new TranslationRegion{Text="Jan 2, 2026 · Alex Green",Box=new Rect(15,91,180,14)}
        };
        var raw=rows.Select(r=>r.Text).ToArray();
        var job=new CaptureTranslationJob(raw,"zh","offline",rows);
        var values=job.Run((batch,c,t,p)=>{
            check(batch.SequenceEqual(new[]{"Culture","This year's outdoor festival opens in early summer."}),
                "offline English headlines get sentence boundaries without sending a dateline");
            return System.Threading.Tasks.Task.FromResult(new[]{"文化","今年的户外节将于初夏开幕。"});
        },null,CancellationToken.None).GetAwaiter().GetResult();
        check(values[1].EndsWith("开幕")&&values[2]==raw[2]&&raw.SequenceEqual(rows.Select(r=>r.Text)),
            "synthetic punctuation stays out of the result and author pixels are retained");
        check(new CaptureTranslationJob(raw,"zh","google",rows).Completed==0&&new CaptureTranslationJob(raw,"en","offline",rows).Completed==0,
            "online providers and reverse translation do not inherit offline headline rules");
        rows[0].Text="HTML";
        rows[2].Text="Jan 2, 2026 is the deadline.";
        raw=rows.Select(r=>r.Text).ToArray();
        new CaptureTranslationJob(raw,"zh","offline",rows).Run((batch,c,t,p)=>{
            check(batch.SequenceEqual(raw),"short acronyms and dates within sentences are not rewritten");
            return System.Threading.Tasks.Task.FromResult(new[]{"HTML","标题","截止日期"});
        },null,CancellationToken.None).GetAwaiter().GetResult();
    }
    internal static void Run(Action<bool,string> check){
        CheckHeadline(check);
        var token=CancellationToken.None;
        var one=Band(false);var two=Band(true);
        var page=new OcrPage();
        var first=Word("A completely recognized row",0,new Rect(63,21,165,18));
        page.Words.Add(first);
        check(!KoreanOcr.NeedsSecondReading(one,page,token),"selection handles do not stretch a complete row across blank space");
        check(KoreanOcr.NeedsSecondReading(two,page,token),"an unread second column still receives language review");
        first.Confidence=.52;
        check(KoreanOcr.NeedsSecondReading(one,page,token),"weak text remains eligible for a second reading");
        first.Confidence=.97;
        page.Words.Add(Word("Other column",1,new Rect(309,21,99,18)));
        check(!KoreanOcr.NeedsSecondReading(two,page,token),"two reliable labels do not have to account for their gutter");
        page.Words[1].Line=0;
        page.Words[1].Confidence=.56;
        check(KoreanOcr.NeedsSecondReading(two,page,token),"a weak second field cannot borrow confidence across a wide gutter on the same baseline");
        page.Words[1].Confidence=.97;
        check(!KoreanOcr.NeedsSecondReading(two,page,token),"a reliable second field on the same baseline needs no fallback");
        page.Words.Clear();
        for(int i=0;i<2;i++)page.Words.Add(Word("Duplicate",i,new Rect(63,21,66,18)));
        check(KoreanOcr.NeedsSecondReading(one,page,token),"overlapping detections do not double-count the same strokes");
        bool cancelled=false;
        try{KoreanOcr.NeedsSecondReading(one,page,new CancellationToken(true));}catch(OperationCanceledException){cancelled=true;}
        check(cancelled,"an abandoned selection stops reading before a fallback pass");

        foreach(bool structured in new[]{true,false})foreach(double scale in new[]{.75,1,1.5,2}){
            var story=Story(scale,structured);
            var blocks=ImageTranslation.Regions(story);
            check(blocks.Count==3&&blocks[0].Lines==1&&blocks[1].Lines==3&&blocks[2].Lines==1,
                "separate heading, wrapped headline and metadata at scale "+scale+" structured="+structured);
            check(blocks[1].Text=="A very long headline\ncontinues across\nthree lines"&&
                blocks[1].Box==Rect.Union(story.Words[1].Box,story.Words[3].Box)&&
                blocks.SelectMany(b=>b.SourceLines).Select(l=>l.Box).SequenceEqual(story.Words.Select(w=>w.Box)),
                "subpixel line geometry and source order are unchanged by grouping");
            check(OcrCorrection.FindRegion(story,story.Words[4].TextStart,2)==2,
                "the metadata can be selected independently of the title");
            var edited=OcrCorrection.Apply(story,1,"Replacement text");
            check(ImageTranslation.Regions(edited)[1].Text=="Replacement text"&&edited.TranslationRegions[1].SourceLines.Count==3,
                "correction retains its text and original physical lines");
            blocks[1].SourceLines[0].Text="edited";
            check(ImageTranslation.Regions(story)[1].SourceLines[0].Text==story.Words[1].Text,
                "changing a returned region does not mutate the cached source");
        }
        var custom=Story(1,true);
        custom.TranslationRegions[0].Text="A replacement covering all five lines";
        check(ImageTranslation.Regions(custom).Single().Text==custom.TranslationRegions[0].Text,
            "previously corrected input is never rebuilt from obsolete OCR lines");
    }
}
